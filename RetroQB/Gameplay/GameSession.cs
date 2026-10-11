using System.Numerics;
using RetroQB.AI;
using RetroQB.Core;
using RetroQB.Entities;
using RetroQB.Gameplay.Controllers;
using RetroQB.Gameplay.Replay;
using RetroQB.Input;
using RetroQB.Rendering;

namespace RetroQB.Gameplay;

/// <summary>
/// Orchestrates the game session by coordinating specialized controllers.
/// Each controller handles a single responsibility following SOLID principles.
/// </summary>
public sealed class GameSession : IDisposable
{
    private bool _timedDefault;
    /// <summary>Normal launch with injectable input/storage for release verification.</summary>
    public static GameSession CreateTimed(IGameInput input, Random random, PlayerRecordStore records)
    {
        if (records.Ruleset != MatchRuleset.TwoSidedTimed) throw new ArgumentException("Normal play requires timed-season records.");
        return new(input, random, records) { _timedDefault = true };
    }
    private FullMatchSession? _fullMatch;
    public FullMatchSession? FullMatch => TimedSeason?.Current ?? _fullMatch;
    public TimedSeason? TimedSeason { get; private set; }
    private readonly FullMatchRenderer _fullMatchRenderer = new();
    public void StartTimedMatch(int seed, double quarterSeconds = 180, TimedMatch? match = null, Defense.DefensiveEngineMode engine = Defense.DefensiveEngineMode.Production)
    {
        var user = TeamCatalog.Get("ballers"); var cpu = TeamCatalog.ForStage(SeasonStage.RegularSeason);
        TimedSeason = null;
        _fullMatch = new(_input, seed, match ?? new(user, cpu, user.Id, quarterSeconds: quarterSeconds), engine);
    }

    public void StartTimedSeason(int seed, string playerName, PlayerRecordStore? store = null, double quarterSeconds = 180,
        TeamDefinition? team = null, Defense.DefensiveEngineMode engine = Defense.DefensiveEngineMode.Production)
        => TimedSeason = new(_input, seed, team ?? TeamCatalog.Get("ballers"), playerName,
            store ?? new PlayerRecordStore(MatchRuleset.TwoSidedTimed), quarterSeconds, arcadeRules: _timedDefault, engine: engine);

    public void UpdateTimedMatch(float dt, MatchInput input, bool accept = false)
    {
        if (TimedSeason != null) TimedSeason.Update(dt, input, accept);
        else FullMatch!.Update(dt, input);
    }
    private const int WinningScore = 21;

    // Core managers
    private readonly GameStateManager _stateManager;
    private readonly PlayManager _playManager;
    private readonly IStatisticsTracker _statsTracker;
    private readonly IGameInput _input;
    private readonly Random _sessionRng;

    // Controllers (Single Responsibility)
    private readonly PlaySetupController _playSetupController;
    private readonly PlayExecutionController _playExecutionController;
    private readonly BallController _ballController;
    private readonly TackleController _tackleController;
    private readonly OverlapResolver _overlapResolver;
    private readonly ReceiverPriorityManager _receiverPriorityManager;
    private readonly DrawingController _drawingController;
    private readonly PlaybookBrowser _playbookBrowser;
    internal PlaybookBrowser LegacyBrowser => _playbookBrowser;
    private readonly MenuController _menuController;
    private readonly ReplayRecorder _replayRecorder;
    private readonly ReplayClipStore _replayClipStore;
    private readonly ReplayPlayer _replayPlayer;
    private readonly ReplayStateHandler _replayStateHandler;

    // Defensive AI
    private readonly DefensiveMemory _defensiveMemory = new();
    private readonly DefensiveCoordinator _defensiveCoordinator;

    // Team attributes
    private OffensiveTeamAttributes _offensiveTeam = OffensiveTeamAttributes.Default;
    private DefensiveTeamAttributes _defensiveTeam = DefensiveTeamAttributes.Default;

    // Season progression
    private SeasonStage _currentStage = SeasonStage.RegularSeason;
    public SeasonStage CurrentStage => TimedSeason?.Stage ?? _currentStage;
    private readonly SeasonSummary _seasonSummary = new();
    private readonly PlayerRecordStore _playerRecordStore;

    // Entity state (managed by PlayEntities)
    private readonly PlayEntities _entities = new();

    // Play state
    private string _lastPlayText = string.Empty;
    private string _driveOverText = string.Empty;
    private string _driveOverDetailText = string.Empty;
    private string _driveOverPlayText = string.Empty;
    private bool _qbPastLos;
    private FieldGoalAttempt? _fieldGoal;
    private float _playOverTimer;
    private float _playOverDuration = 1.25f;
    private bool _manualPlaySelection;
    private bool _autoPlaySelectionDone;
    private bool _usesZoneResponsibilities;
    private bool _isUnderneathManCoverage;
    private CoverageScheme _coverageScheme;
    private List<string> _blitzers = new();
    private int _selectedTeamIndex;
    private float _crowdMomentum;
    private float _crowdAnimationTime;
    private float _crowdReactionAge = -1f;
    private float _crowdReactionStrength;
    private float _crowdReactionFieldY;
    private bool _crowdReactionForHome;
    private float _crowdSurge;
    private float _crowdCarryoverBuzz;
    private float _crowdCarryoverMomentum;
    private float _liveCrowdMomentum;
    private float _liveCrowdSurge;
    private string _homeCrowdChant = string.Empty;
    private float _homeCrowdChantTimer;
    private float _homeCrowdChantDuration;
    private Vector2 _homeCrowdChantWorldPosition = new(Constants.FieldWidth * 0.5f, Constants.EndZoneDepth + 50f);
    private string _playerName = string.Empty;
    private string _nameInput = string.Empty;
    private string _pendingPlayerName = string.Empty;
    private string _nameEntryMessage = string.Empty;
    private bool _isPostSeasonNameEntry;
    private LeaderboardSummary _leaderboardSummary = LeaderboardSummary.Empty;
    private int _driveSummaryScrollOffsetFromLatest;

    public GameSession() : this(
        new GameStateManager(),
        new PlayManager(),
        new InputManager(),
        new FieldRenderer(),
        new HudRenderer(),
        new FireworksEffect(),
        new Random(),
        new FormationFactory(),
        new DefenseFactory(),
        new StatisticsTracker(),
        new ThrowingMechanics(),
        new ReplayRecorder(),
        new ReplayClipStore(),
        new ReplayPlayer(),
        new ReplayStateHandler())
    {
        _timedDefault = true;
        _playerRecordStore = new PlayerRecordStore(MatchRuleset.TwoSidedTimed);
    }

    public GameSession(IGameInput input, Random rng, PlayerRecordStore recordStore) : this(
        new GameStateManager(), new PlayManager(), input, new FieldRenderer(), new HudRenderer(),
        new FireworksEffect(), rng, new FormationFactory(), new DefenseFactory(), new StatisticsTracker(),
        new ThrowingMechanics(), new ReplayRecorder(), new ReplayClipStore(), new ReplayPlayer(),
        new ReplayStateHandler(), recordStore)
    {
    }

    public GameSession(
        GameStateManager stateManager,
        PlayManager playManager,
        IGameInput input,
        FieldRenderer fieldRenderer,
        HudRenderer hudRenderer,
        FireworksEffect fireworks,
        Random rng,
        IFormationFactory formationFactory,
        IDefenseFactory defenseFactory,
        IStatisticsTracker statsTracker,
        IThrowingMechanics throwingMechanics,
        ReplayRecorder replayRecorder,
        ReplayClipStore replayClipStore,
        ReplayPlayer replayPlayer,
        ReplayStateHandler replayStateHandler,
        PlayerRecordStore? recordStore = null)
    {
        _sessionRng = rng;
        _playerRecordStore = recordStore ?? new PlayerRecordStore();
        _stateManager = stateManager;
        _playManager = playManager;
        _playbookBrowser = new(playManager);
        _statsTracker = statsTracker;
        _input = input;
        _replayRecorder = replayRecorder;
        _replayClipStore = replayClipStore;
        _replayPlayer = replayPlayer;
        _replayStateHandler = replayStateHandler;

        _defensiveCoordinator = new DefensiveCoordinator(_defensiveMemory);

        // Initialize controllers
        _overlapResolver = new OverlapResolver();
        _receiverPriorityManager = new ReceiverPriorityManager();
        _menuController = new MenuController(input);
        
        _playSetupController = new PlaySetupController(formationFactory, defenseFactory, _defensiveCoordinator, rng);
        _playExecutionController = new PlayExecutionController(input, new BlockingController());
        _ballController = new BallController(rng, throwingMechanics, statsTracker, _receiverPriorityManager);
        _tackleController = new TackleController(rng, _overlapResolver);
        _drawingController = new DrawingController(fieldRenderer, hudRenderer, fireworks, _receiverPriorityManager);

        InitializeDrive();
        _stateManager.SetState(GameState.MainMenu);
    }

    /// <summary>
    /// Sets the offensive team attributes for the current game.
    /// </summary>
    public void SetOffensiveTeam(OffensiveTeamAttributes team)
    {
        _offensiveTeam = team ?? OffensiveTeamAttributes.Default;
    }

    /// <summary>
    /// Sets the defensive team attributes for the current game.
    /// </summary>
    public void SetDefensiveTeam(DefensiveTeamAttributes team)
    {
        _defensiveTeam = team ?? DefensiveTeamAttributes.Default;
    }

    /// <summary>
    /// Gets the current offensive team attributes.
    /// </summary>
    public OffensiveTeamAttributes OffensiveTeam => _offensiveTeam;

    /// <summary>
    /// Gets the current defensive team attributes.
    /// </summary>
    public DefensiveTeamAttributes DefensiveTeam => _defensiveTeam;

    private void InitializeDrive()
    {
        _playManager.StartNewDrive();
        SetupEntities();
        ResetPlayState();
        _replayRecorder.Reset();
        _drawingController.Fireworks.Clear();
    }

    private void InitializeGame()
    {
        _seasonSummary.SaveGameStart(_statsTracker.BuildSnapshot());
        _playManager.StartNewGame();
        _defensiveMemory.Reset();
        SetDefensiveTeamForStage(_currentStage);
        SetupEntities();
        ResetPlayState();
        _replayRecorder.Reset();
        _drawingController.Fireworks.Clear();
        _stateManager.SetState(GameState.Pregame);
    }

    /// <summary>
    /// Selects and applies a defensive team appropriate to the current season stage.
    /// Higher stages get harder defenses with boosted attributes.
    /// </summary>
    private void SetDefensiveTeamForStage(SeasonStage stage)
    {
        DefensiveTeamAttributes baseDefense = stage switch
        {
            SeasonStage.RegularSeason => DefensiveTeamPresets.ScarletGuard,
            SeasonStage.Playoff => DefensiveTeamPresets.CrimsonRush,
            SeasonStage.SuperBowl => DefensiveTeamPresets.BloodlineBastion,
            _ => DefensiveTeamPresets.ScarletGuard
        };

        SetDefensiveTeam(TeamDifficulty.ScaleDefense(baseDefense, stage));
    }

    /// <summary>
    /// Advances to the next season stage and starts a fresh game for that stage.
    /// </summary>
    private void AdvanceToNextStage()
    {
        var nextStage = _currentStage.GetNextStage();
        if (nextStage.HasValue)
        {
            _currentStage = nextStage.Value;
            InitializeGame();
        }
    }

    private void ResetPlayState()
    {
        _playbookBrowser.Close();
        _fieldGoal = null;
        _lastPlayText = string.Empty;
        ClearDriveOverBanner();
        _driveSummaryScrollOffsetFromLatest = 0;
        _playOverTimer = 0f;
        _playOverDuration = 1.25f;
        _manualPlaySelection = false;
        _autoPlaySelectionDone = false;
        _crowdMomentum = 0f;
        _crowdAnimationTime = 0f;
        _crowdReactionAge = -1f;
        _crowdReactionStrength = 0f;
        _crowdSurge = 0f;
        _crowdCarryoverBuzz = 0f;
        _crowdCarryoverMomentum = 0f;
        _liveCrowdMomentum = 0f;
        _liveCrowdSurge = 0f;
        _homeCrowdChant = string.Empty;
        _homeCrowdChantTimer = 0f;
        _homeCrowdChantDuration = 0f;
        _homeCrowdChantWorldPosition = new Vector2(Constants.FieldWidth * 0.5f, Constants.EndZoneDepth + 50f);
    }

    private void SetupEntities()
    {
        var context = new DefensiveContext(
            _playManager.LineOfScrimmage,
            _playManager.Distance,
            _playManager.Down,
            _playManager.Score,
            _playManager.AwayScore,
            _currentStage,
            _playManager.FirstDownLine);

        // Single decision point for coverage; blitz is resolved after route/personnel setup.
        var call = _defensiveCoordinator.DecideCoverage(context, _sessionRng);
        // Legacy season adapter selects pressure before setup. Setup consumes the final decision.
        var formation = new FormationFactory().CreateFormation(_playManager.SelectedPlay, context.LineOfScrimmage, _offensiveTeam);
        RouteAssigner.AssignRoutes(formation.Receivers, _playManager.SelectedPlay);
        var personnel = DefensivePersonnelPolicy.Create(formation.Receivers, context);
        call = call with { Blitz = _defensiveCoordinator.DecideBlitz(call.Scheme, context, _defensiveTeam, personnel, _sessionRng) };

        var result = _playSetupController.SetupPlay(
            _playManager.SelectedPlay,
            context,
            call,
            _offensiveTeam,
            _defensiveTeam);

        _entities.LoadFrom(result);
        _usesZoneResponsibilities = result.UsesZoneResponsibilities;
        _isUnderneathManCoverage = result.IsUnderneathManCoverage;
        _coverageScheme = result.CoverageScheme;
        _blitzers = result.Blitzers;

        // Reset controllers for new play
        _ballController.Reset(_playManager.LineOfScrimmage);
        _tackleController.Reset();
        _playExecutionController.Reset();
        _receiverPriorityManager.AssignPriorities(_entities.Receivers);
        _playManager.SelectedReceiver = _receiverPriorityManager.GetFirstReceiverIndex();
    }

    public void Update(float dt)
    {
        if (FullMatch != null)
        {
            FullMatch.Drive.Execution.ScreenRelativeDefensiveInput = true;
            bool focused = _input.IsFocused();
            if (_timedDefault && focused && TimedSeason is { Complete: true, Saved: true } && _input.IsEnterPressed())
            {
                _playerName = TimedSeason.PlayerName;
                TimedSeason = null; _fullMatch = null; _stateManager.SetState(GameState.MainMenu);
                return;
            }
            TimedSeason?.EditName(_input.ReadTextInput(18), _input.IsBackspacePressed());
            var input = new MatchInput(Call: FullMatch.HumanOnDefense ? _input.GetDefensivePlaySelection() : _input.GetPassPlaySelection(), Run: _input.GetRunPlaySelection(),
                Ready: _input.IsSpacePressed(), Kick: _input.IsFieldGoalPressed(), Punt: _input.IsPuntPressed(),
                Kneel: _input.IsKneelPressed(), Flip: FullMatch.HumanOnDefense ? _input.IsDefensiveFlipPressed() : _input.IsFlipPlayPressed(), Timeout: _input.IsTimeoutPressed(),
                Pause: _input.IsEscapePressed(), Replay: _input.IsReplayPressed(), Restart: _input.IsRestartPressed(),
                Statistics: _input.IsStatisticsPressed(), SummaryScroll: _input.IsDriveSummaryScrollOlderPressed() ? 1 : _input.IsDriveSummaryScrollNewerPressed() ? -1 : 0, Focused: focused,
                DefensiveVariantStep: _input.GetDefensiveVariantStep(), DefensivePersonnel: _input.IsDefensivePersonnelPressed(), DefensiveFront: _input.IsDefensiveFrontPressed(),
                Browser: _input.GetBrowserInput());
            bool accept = focused && _input.IsEnterPressed()
                && (TimedSeason?.Pregame == true || FullMatch.Timed.Finished || TimedSeason?.Complete == true);
            // Consume edges once; bounded physics steps prevent a slow frame from skipping contact.
            float remaining = Math.Clamp(float.IsFinite(dt) ? dt : 0, 0, .1f);
            do
            {
                float step = Math.Min(remaining, 1f / 60);
                UpdateTimedMatch(step, input, accept); remaining -= step;
                input = new(Focused: focused); accept = false;
            } while (remaining > .00001f);
            return;
        }
        if (CanRestartCurrentSession() && _input.IsRestartPressed())
        {
            HandleRestart();
            return;
        }

        if (_input.IsEscapePressed() && !(_stateManager.State == GameState.PreSnap && _playbookBrowser.IsOpen))
        {
            if (!_stateManager.IsPaused && _stateManager.State == GameState.FieldGoal && _fieldGoal?.Phase == KickPhase.Setup)
            {
                _fieldGoal = null;
                _stateManager.SetState(GameState.PreSnap);
                return;
            }
            _stateManager.TogglePause();
        }

        if (_stateManager.IsPaused)
        {
            return;
        }

        _drawingController.UpdateFireworks(dt);
        if (_stateManager.State != GameState.Replay)
        {
            bool moving = _stateManager.State == GameState.PlayActive;
            void Animate(Entity? actor) => actor?.Animation.Update(dt, moving ? actor.Velocity : Vector2.Zero);
            Animate(_entities.Qb);
            foreach (var actor in _entities.Receivers) Animate(actor);
            foreach (var actor in _entities.Blockers) Animate(actor);
            foreach (var actor in _entities.Defenders) Animate(actor);
        }
        UpdateCrowdEnergy(dt);
        UpdateDriveSummaryScroll();

        if (_stateManager.State == GameState.PlayOver)
        {
            _playOverTimer += dt;
        }

        switch (_stateManager.State)
        {
            case GameState.MainMenu:
                HandleMainMenu();
                break;
            case GameState.PlayerNameEntry:
                HandlePlayerNameEntry();
                break;
            case GameState.NameConflict:
                HandleNameConflict();
                break;
            case GameState.Pregame:
                if (_menuController.IsConfirmPressed())
                {
                    _stateManager.SetState(GameState.PreSnap);
                }
                break;
            case GameState.PreSnap:
                HandlePreSnap();
                break;
            case GameState.FieldGoal:
                HandleFieldGoal(dt);
                break;
            case GameState.PlayActive:
                HandlePlayActive(dt);
                break;
            case GameState.Replay:
                HandleReplay(dt);
                break;
            case GameState.PlayOver:
                HandlePlayOver();
                break;
            case GameState.DriveOver:
                HandleDriveOver();
                break;
            case GameState.StageComplete:
                HandleStageComplete();
                break;
            case GameState.GameOver:
                HandleGameOver();
                break;
        }
    }

    private void HandleRestart()
    {
        _statsTracker.RestoreSnapshot(_seasonSummary.RestoreGameStart());
        ClearNameEntryState();
        _leaderboardSummary = LeaderboardSummary.Empty;
        ResetReplayPresentationState();
        _stateManager.ClearPause();
        ResetReplayState();
        StartFreshGame();
    }

    private void HandleMainMenu()
    {
        _leaderboardSummary = BuildMenuLeaderboardSummary();
        bool confirmed = _menuController.UpdateMainMenu(OffensiveTeamPresets.StandardTeamCount);
        IReadOnlyList<OffensiveTeamAttributes> teams = GetMenuTeams();
        _selectedTeamIndex = Math.Clamp(_menuController.SelectedTeamIndex, 0, teams.Count - 1);

        if (confirmed)
        {
            if (_selectedTeamIndex < 0 || _selectedTeamIndex >= teams.Count)
            {
                _selectedTeamIndex = 0;
            }

            _menuController.CloseLeaderboard();
            SetOffensiveTeam(teams[_selectedTeamIndex]);
            if (_timedDefault)
            {
                var team = TeamCatalog.Selectable.Single(t => t.Name == _offensiveTeam.Name);
                StartTimedSeason(_sessionRng.Next(), "", _playerRecordStore, team: team);
                return;
            }
            StartSeasonFromMenu();
        }
    }

    private void HandlePlayerNameEntry()
    {
        string typedText = _input.ReadTextInput(InputManager.MaxPlayerNameLength);
        if (!string.IsNullOrEmpty(typedText) && _nameInput.Length < InputManager.MaxPlayerNameLength)
        {
            int available = InputManager.MaxPlayerNameLength - _nameInput.Length;
            if (typedText.Length > available)
            {
                typedText = typedText[..available];
            }

            _nameInput += typedText;
        }

        if (_input.IsBackspacePressed() && _nameInput.Length > 0)
        {
            _nameInput = _nameInput[..^1];
        }

        if (!_input.IsEnterPressed())
        {
            return;
        }

        string normalizedName = PlayerRecordStore.NormalizeName(_nameInput);
        if (string.IsNullOrWhiteSpace(normalizedName))
        {
            _nameEntryMessage = "Enter a player name first.";
            return;
        }

        if (_isPostSeasonNameEntry)
        {
            _playerName = normalizedName;
            _nameInput = normalizedName;
            _pendingPlayerName = string.Empty;
            _nameEntryMessage = string.Empty;
            if (!TrySaveSeasonLeaderboard())
            {
                _nameEntryMessage = _playerRecordStore.StatusMessage;
                return;
            }

            _isPostSeasonNameEntry = false;
            if (_leaderboardSummary.IsOnPodium)
            {
                _drawingController.Fireworks.Trigger(_leaderboardSummary.IsFirstPlace ? 4.2f : 3.2f);
            }

            ResetPlayState();
            _drawingController.Fireworks.Clear();
            _currentStage = SeasonStage.RegularSeason;
            _seasonSummary.Reset();
            _menuController.ResetSecretTeamSelection(OffensiveTeamPresets.StandardTeamCount);
            _stateManager.SetState(GameState.MainMenu);
            _menuController.OpenLeaderboard();
            return;
        }

        StartSeasonForPlayer(normalizedName);
    }

    private void HandleNameConflict()
    {
        int? choice = _input.GetNameConflictChoice();
        if (!choice.HasValue)
        {
            return;
        }

        if (choice.Value == 1)
        {
            StartSeasonForPlayer(_pendingPlayerName);
            return;
        }

        _nameInput = _pendingPlayerName;
        _pendingPlayerName = string.Empty;
        _nameEntryMessage = "That name already exists. Change it or press 1 next time.";
        _stateManager.SetState(GameState.PlayerNameEntry);
    }

    private void HandlePreSnap()
    {
        _playManager.RecommendationRoster = _offensiveTeam;
        var browserInput = _input.GetBrowserInput();
        if (browserInput.Toggle && !_playbookBrowser.IsOpen && _playManager.EnsureSituationCallSheet()) SetupEntities();
        if (_playbookBrowser.IsOpen || browserInput.Toggle)
        {
            _playbookBrowser.Team = _offensiveTeam;
            string? id = _playbookBrowser.Update(browserInput);
            if (id != null)
            {
                _playManager.SelectCatalogPlay(id, _sessionRng, rerollWildcard: false);
                if (_playManager.SelectedPlay.IsFlipped != _playbookBrowser.Preview!.IsFlipped) _playManager.FlipSelectedPlay();
                _manualPlaySelection = true; SetupEntities();
            }
            return;
        }
        if (_input.IsFieldGoalPressed())
        {
            _fieldGoal = new FieldGoalAttempt(_playManager.LineOfScrimmage);
            _stateManager.SetState(GameState.FieldGoal);
            return;
        }
        if (TryEnterReplayFromState(GameState.PreSnap))
        {
            return;
        }

        bool playChanged = _playManager.EnsureSituationCallSheet();
        
        // Check for pass play selection (1-9, 0)
        int? passSelection = _input.GetPassPlaySelection();
        if (passSelection.HasValue)
        {
            playChanged = _playManager.SelectPassPlay(passSelection.Value, _sessionRng);
            _manualPlaySelection = true;
        }

        // Check for run play selection (Q-P)
        int? runSelection = _input.GetRunPlaySelection();
        if (runSelection.HasValue)
        {
            playChanged = _playManager.SelectRunPlay(runSelection.Value, _sessionRng);
            _manualPlaySelection = true;
        }

        if (!passSelection.HasValue && !runSelection.HasValue && !_manualPlaySelection && !_autoPlaySelectionDone)
        {
            playChanged = _playManager.AutoSelectPlayBySituation(_sessionRng) || playChanged;
            _autoPlaySelectionDone = true;
        }

        if (_input.IsFlipPlayPressed())
        {
            _playManager.FlipSelectedPlay();
            _manualPlaySelection = true;
            playChanged = true;
        }

        if (playChanged)
        {
            SetupEntities();
        }

        if (_input.IsSpacePressed())
        {
            _replayClipStore.Clear();
            _replayPlayer.Unload();
            _playManager.StartPlay();
            _playManager.StartPlayRecord(_isUnderneathManCoverage, _coverageScheme, _blitzers);
            _replayRecorder.Begin(_playManager.PlayNumber);
            _stateManager.SetState(GameState.PlayActive);
        }
    }

    private void HandlePlayActive(float dt)
    {
        _qbPastLos = _entities.Qb.Position.Y > _playManager.LineOfScrimmage + 0.1f &&
                     _entities.Ball.State == BallState.HeldByQB;

        // Update all entities
        _playExecutionController.UpdatePlay(
            _entities.Qb,
            _entities.Ball,
            _entities.Receivers,
            _entities.Defenders,
            _entities.Blockers,
            _playManager,
            _qbPastLos,
            _usesZoneResponsibilities,
            _isUnderneathManCoverage,
            ClampToField,
            dt);

        // Resolve overlaps
        _overlapResolver.ResolveOverlaps(
            _entities.Qb,
            _entities.Ball,
            _entities.Receivers,
            _entities.Blockers,
            _entities.Defenders,
            _playManager.LineOfScrimmage,
            ClampToField,
            _playExecutionController.Backfield);

        _replayRecorder.Capture(
            _entities.Qb,
            _entities.Ball,
            _entities.Receivers,
            _entities.Blockers,
            _entities.Defenders,
            _playManager.LineOfScrimmage,
            _playManager.FirstDownLine,
            dt, _playManager.Down);

        // Handle ball state
        HandleBall(dt);
        _playExecutionController.ObservePossession(_entities.Ball, _playManager);

        // Check for tackle or score
        CheckTackleOrScore();
    }

    private void HandleBall(float dt)
    {
        var result = _ballController.Update(
            _entities.Ball,
            _entities.Qb,
            _entities.Receivers,
            _entities.Defenders,
            _offensiveTeam,
            _defensiveTeam,
            _playManager.SelectedReceiver,
            dt);

        switch (result)
        {
            case BallUpdateResult.Incomplete:
                EndPlay(incomplete: true);
                return;
            case BallUpdateResult.PassDefended:
                EndPlay(passDefended: true);
                return;
            case BallUpdateResult.Intercepted:
                EndPlay(intercepted: true);
                return;
        }

        // Handle throw input
        if (_playExecutionController.Backfield.AllowsThrow)
        {
            _ballController.HandleThrowInput(
                _entities.Ball,
                _entities.Qb,
                _entities.Receivers,
                _entities.Defenders,
                _playManager,
                _offensiveTeam,
                _qbPastLos,
                _input.GetThrowTarget());
        }
    }

    private void CheckTackleOrScore()
    {
        var result = _tackleController.CheckTackleOrScore(
            _entities.Ball,
            _entities.Qb,
            _entities.Defenders,
            _offensiveTeam,
            ClampToField,
            _playManager.LineOfScrimmage);

        switch (result)
        {
            case TackleCheckResult.Tackle:
                EndPlay(tackle: true);
                break;
            case TackleCheckResult.Touchdown:
                EndPlay(touchdown: true);
                break;
        }
    }

    private void HandlePlayOver()
    {
        if (TryEnterReplayFromState(GameState.PlayOver))
        {
            return;
        }

        if (_playOverTimer >= _playOverDuration)
        {
            _stateManager.SetState(GameState.PreSnap);
            SetupEntities();
            _lastPlayText = string.Empty;
            _manualPlaySelection = false;
            _autoPlaySelectionDone = false;
        }
    }

    private void HandleDriveOver()
    {
        if (TryEnterReplayFromState(GameState.DriveOver))
        {
            return;
        }

        if (_menuController.IsConfirmPressed())
        {
            InitializeDrive();
            _stateManager.SetState(GameState.PreSnap);
        }
    }

    private void HandleStageComplete()
    {
        if (TryEnterReplayFromState(GameState.StageComplete))
        {
            return;
        }

        if (_menuController.IsRestartPressed())
        {
            HandleRestart();
            return;
        }

        if (_menuController.IsConfirmPressed())
        {
            AdvanceToNextStage();
        }
    }

    private void HandleGameOver()
    {
        if (TryEnterReplayFromState(GameState.GameOver))
        {
            return;
        }

        if (_menuController.IsRestartPressed())
        {
            HandleRestart();
            return;
        }

        if (_menuController.IsConfirmPressed())
        {
            ResetReplayPresentationState();
            ClearNameEntryState();
            _currentStage = SeasonStage.RegularSeason;
            _seasonSummary.Reset();
            _leaderboardSummary = LeaderboardSummary.Empty;
            _menuController.ResetSecretTeamSelection(OffensiveTeamPresets.StandardTeamCount);
            _stateManager.SetState(GameState.MainMenu);
        }
    }

    private void HandleReplay(float dt)
    {
        _replayStateHandler.Update(dt, _input, _replayPlayer, _stateManager);
    }

    private void EndPlay(bool tackle = false, bool incomplete = false, bool passDefended = false, bool intercepted = false, bool touchdown = false)
    {
        if (_ballController.PassAttemptedThisPlay && intercepted)
        {
            _statsTracker.RecordInterception();
        }

        float gain = 0f;
        bool wasRun = false;
        bool isSack = false;
        int sackYardsLost = 0;
        string? catcherLabel = null;
        string? ballCarrierLabel = null;
        RouteType? catcherRoute = null;

        if (!incomplete && !passDefended && !intercepted && _entities.Ball.Holder != null)
        {
            gain = MathF.Round(_entities.Ball.Holder.Position.Y - _ballController.PlayStartLos);
            if (_ballController.PassCompletedThisPlay && _ballController.PassCatcher != null)
            {
                _statsTracker.RecordPassYards(_ballController.PassCatcher.Slot, (int)gain, touchdown);
                catcherLabel = GetCatcherLabel(_ballController.PassCatcher);
                catcherRoute = _ballController.PassCatcher.Route;
            }

            if (_entities.Ball.Holder is Receiver ballCarrier && ballCarrier.IsRunningBack)
            {
                _statsTracker.RecordRushYards((int)gain, touchdown);
                wasRun = true;
                ballCarrierLabel = GetCatcherLabel(ballCarrier);
            }
            else if (_entities.Ball.Holder is Quarterback)
            {
                if (tackle && gain < 0f)
                {
                    isSack = true;
                    sackYardsLost = (int)MathF.Abs(gain);
                    _statsTracker.RecordSack(sackYardsLost);
                }
                else
                {
                    _statsTracker.RecordQbRushYards((int)gain, touchdown);
                    wasRun = true;
                    ballCarrierLabel = "QB";
                }
            }
        }

        float spot = _playManager.LineOfScrimmage;
        if (tackle && _entities.Ball.Holder != null)
        {
            spot = _entities.Ball.Holder.Position.Y;
        }
        else if (touchdown)
        {
            spot = Constants.EndZoneDepth + 100f;
        }

        // Preserve the terminal catch/contact pose and the original down before
        // resolving the drive advances its markers to the next play.
        _replayRecorder.Capture(_entities.Qb, _entities.Ball, _entities.Receivers,
            _entities.Blockers, _entities.Defenders, _playManager.LineOfScrimmage,
            _playManager.FirstDownLine, 0f, _playManager.Down);
        PlayResult result = _playManager.ResolvePlay(spot, incomplete, passDefended, intercepted, touchdown, tackleMessageOverride: isSack ? $"SACK! -{sackYardsLost} yds" : null);

        ReplayClip? clip = _replayRecorder.FinalizeClip(result.Outcome);
        _replayClipStore.Store(clip);

        _playManager.FinalizePlayRecord(result.Outcome, gain, catcherLabel, catcherRoute, wasRun, ballCarrierLabel, isSack, sackYardsLost);

        // Feed the result to defensive memory so it learns for future plays
        var lastRecord = _playManager.PlayRecords.LastOrDefault();
        if (lastRecord != null)
        {
            _seasonSummary.RecordPlay(lastRecord);
            _defensiveMemory.RecordOutcome(lastRecord);
        }

        if (touchdown)
        {
            _drawingController.Fireworks.Trigger();
            _drawingController.ScreenEffects.TriggerShake(5f, 0.15f);
            _drawingController.ScreenEffects.TriggerFlash(new Raylib_cs.Color(255, 255, 255, 255), 60, 0.15f);
            _playOverDuration = 2.6f;
        }
        else if (intercepted)
        {
            _drawingController.ScreenEffects.TriggerShake(6f, 0.18f);
            _drawingController.ScreenEffects.TriggerFlash(new Raylib_cs.Color(220, 70, 60, 255), 45, 0.12f);
            _playOverDuration = 1.25f;
        }
        else if (tackle)
        {
            bool isQbHit = _entities.Ball.State == BallState.HeldByQB || _entities.Ball.Holder is Quarterback;
            bool isBigPlay = gain >= 20f;

            if (isQbHit)
            {
                _drawingController.ScreenEffects.TriggerShake(5f, 0.15f);
            }
            else if (isBigPlay)
            {
                _drawingController.ScreenEffects.TriggerShake(4f, 0.12f);
            }

            _playOverDuration = 1.25f;
        }
        else
        {
            _playOverDuration = 1.25f;
        }

        Vector2 playEndPosition = GetPlayEndPosition();
        _lastPlayText = result.Message;
        _playOverTimer = 0f;
        ApplyCrowdReaction(result, gain, isSack, playEndPosition);

        CompleteResolvedPlay(result, lastRecord);
    }

    private void HandleFieldGoal(float dt)
    {
        if (_fieldGoal is not { } kick) return;
        if (kick.Phase == KickPhase.Setup)
        {
            if (_input.IsSpacePressed() && kick.InRange)
            {
                kick.PressSpace();
                ResetReplayState();
            }
            return;
        }
        if (kick.Phase == KickPhase.Result)
        {
            if (_input.IsEnterPressed()) FinishFieldGoal();
            return;
        }
        // Read the press before advancing the marker so it matches the displayed position.
        if (_input.IsSpacePressed()) kick.PressSpace();
        kick.Update(dt);
    }

    private void FinishFieldGoal()
    {
        if (_fieldGoal is not { Phase: KickPhase.Result } kick) return;
        var result = _playManager.ResolveFieldGoal(kick);
        _fieldGoal = null;
        _lastPlayText = result.Message;
        CompleteResolvedPlay(result, _playManager.PlayRecords.Last());
    }

    private void CompleteResolvedPlay(PlayResult result, PlayRecord? lastRecord)
    {
        if (_playManager.Score >= WinningScore || _playManager.AwayScore >= WinningScore)
        {
            // Record the game result for the season summary
            var snap = _statsTracker.BuildSnapshot();
            _seasonSummary.RecordGame(_currentStage, _playManager.Score, _playManager.AwayScore, snap);

            if (_playManager.Score >= WinningScore)
            {
                // Player won this stage
                var nextStage = _currentStage.GetNextStage();
                if (nextStage.HasValue)
                {
                    ClearDriveOverBanner();
                    _driveOverText = $"{_currentStage.GetDisplayName()} WON!";
                    _stateManager.SetState(GameState.StageComplete);
                }
                else
                {
                    ClearDriveOverBanner();
                    _driveOverText = "CHAMPION!";
                    BeginPlayerNameEntry(postSeasonSaveMode: true);
                }
            }
            else
            {
                ClearDriveOverBanner();
                _driveOverText = $"ELIMINATED IN {_currentStage.GetDisplayName()}!";
                BeginPlayerNameEntry(postSeasonSaveMode: true);
            }
            return;
        }

        if (result.Outcome is PlayOutcome.Touchdown or PlayOutcome.Interception or PlayOutcome.Turnover or PlayOutcome.Safety or PlayOutcome.FieldGoalGood or PlayOutcome.FieldGoalMissed)
        {
            SetDriveOverBanner(result, lastRecord);
            _stateManager.SetState(GameState.DriveOver);
        }
        else
        {
            _stateManager.SetState(GameState.PlayOver);
        }
    }

    private string GetCatcherLabel(Receiver catcher)
    {
        return catcher.Slot.GetLabel();
    }

    public void Draw()
    {
        if (FullMatch != null) { _fullMatchRenderer.Draw(FullMatch, TimedSeason, _timedDefault); return; }
        Constants.UpdateFieldRect();
        _drawingController.SetStatsSnapshot(BuildStatsSnapshot());
        bool replayAvailable = _replayClipStore.HasClip;

        if (_stateManager.State == GameState.Replay && _replayPlayer.CurrentFrame is ReplayFrame replayFrame)
        {
            _drawingController.DrawReplay(
                _playManager,
                replayFrame,
                _lastPlayText,
                _driveOverText,
                _driveSummaryScrollOffsetFromLatest,
                _offensiveTeam,
                _defensiveTeam,
                _selectedTeamIndex,
                _playerName,
                _nameInput,
                _pendingPlayerName,
                _nameEntryMessage,
                _leaderboardSummary,
                _stateManager.IsPaused,
                _currentStage,
                _seasonSummary,
                replayAvailable,
                BuildCrowdBackdropState());
            return;
        }

        IReadOnlyList<OffensiveTeamAttributes> menuTeams = GetMenuTeams();

        _drawingController.Draw(
            _playManager,
            _entities.Qb,
            _entities.Ball,
            _entities.Receivers,
            _entities.Blockers,
            _entities.Defenders,
            menuTeams,
            _stateManager.State,
            _lastPlayText,
            _driveOverText,
            _driveOverDetailText,
            _driveOverPlayText,
            _driveSummaryScrollOffsetFromLatest,
            _offensiveTeam,
            _defensiveTeam,
            _selectedTeamIndex,
            _playerName,
            _nameInput,
            _pendingPlayerName,
            _nameEntryMessage,
            _isPostSeasonNameEntry,
            _leaderboardSummary,
            _menuController.ShowLeaderboard,
            _menuController.ShowSecretTeamPrompt,
            _menuController.SecretPasswordInput,
            _menuController.SecretPasswordMessage,
            _stateManager.IsPaused,
            _currentStage,
            _seasonSummary,
            replayAvailable,
            BuildCrowdBackdropState(), _playExecutionController, _fieldGoal, _playbookBrowser);
    }

    private IReadOnlyList<OffensiveTeamAttributes> GetMenuTeams()
    {
        bool includeSecretTeam = _menuController.SelectedTeamIndex >= OffensiveTeamPresets.StandardTeamCount;
        return OffensiveTeamPresets.GetMenuTeams(includeSecretTeam);
    }

    private void ClearDriveOverBanner()
    {
        _driveOverText = string.Empty;
        _driveOverDetailText = string.Empty;
        _driveOverPlayText = string.Empty;
    }

    private void SetDriveOverBanner(PlayResult result, PlayRecord? record)
    {
        if (record == null)
        {
            ClearDriveOverBanner();
            _driveOverText = result.Message;
            return;
        }

        _driveOverText = record.GetDriveOverTitle();
        _driveOverDetailText = record.GetDriveOverDescription(_defensiveTeam.Name);
        _driveOverPlayText = record.GetDriveOverPlayText();
    }

    public void Dispose()
    {
    }

    private void UpdateDriveSummaryScroll()
    {
        if (_stateManager.State is GameState.MainMenu or GameState.PlayerNameEntry or GameState.NameConflict)
        {
            return;
        }

        int maxOffset = Math.Max(0, _playManager.PlayRecords.Count - 1);
        _driveSummaryScrollOffsetFromLatest = Math.Clamp(_driveSummaryScrollOffsetFromLatest, 0, maxOffset);

        int scrollDelta = 0;
        float wheelMove = _input.GetMouseWheelMove();
        if (wheelMove > 0.1f)
        {
            scrollDelta++;
        }
        else if (wheelMove < -0.1f)
        {
            scrollDelta--;
        }

        if (_input.IsDriveSummaryScrollOlderPressed())
        {
            scrollDelta++;
        }

        if (_input.IsDriveSummaryScrollNewerPressed())
        {
            scrollDelta--;
        }

        if (scrollDelta == 0)
        {
            return;
        }

        _driveSummaryScrollOffsetFromLatest = Math.Clamp(_driveSummaryScrollOffsetFromLatest + scrollDelta, 0, maxOffset);
    }

    private void UpdateCrowdEnergy(float dt)
    {
        _crowdAnimationTime += dt;
        if (_crowdReactionAge >= 0f) _crowdReactionAge += dt;
        UpdateLiveCrowdState();

        float situationalBuzzFloor = GetSituationalCrowdFloor();
        float buzzDecay = _crowdCarryoverBuzz > situationalBuzzFloor ? dt * 0.05f : dt * 0.18f;
        _crowdCarryoverBuzz = MoveTowards(_crowdCarryoverBuzz, situationalBuzzFloor, buzzDecay);
        _crowdCarryoverMomentum = MoveTowards(_crowdCarryoverMomentum, 0f, dt * 0.07f);
        _crowdMomentum = MoveTowards(_crowdMomentum, _crowdCarryoverMomentum, dt * 0.16f);
        _crowdSurge = MoveTowards(_crowdSurge, _crowdCarryoverBuzz, dt * 0.12f);

        if (_homeCrowdChantTimer > 0f)
        {
            _homeCrowdChantTimer = MathF.Max(0f, _homeCrowdChantTimer - dt);
            if (_homeCrowdChantTimer <= 0f)
            {
                _homeCrowdChant = string.Empty;
                _homeCrowdChantDuration = 0f;
            }
        }
    }

    private void ApplyCrowdReaction(PlayResult result, float gain, bool isSack, Vector2 playEndPosition)
    {
        float offenseSwing = result.Outcome switch
        {
            PlayOutcome.Touchdown => 1.0f,
            PlayOutcome.Interception => -1.0f,
            PlayOutcome.Turnover => -0.85f,
            PlayOutcome.Safety => -1.0f,
            PlayOutcome.Incomplete => -0.28f,
            PlayOutcome.PassDefended => -0.42f,
            _ => isSack ? -0.78f : Math.Clamp(gain / 22f, -0.7f, 0.8f)
        };

        float highlightLevel = result.Outcome switch
        {
            PlayOutcome.Touchdown => 1.0f,
            PlayOutcome.Interception => 0.92f,
            PlayOutcome.Turnover => 0.85f,
            PlayOutcome.Safety => 0.95f,
            _ => Math.Clamp(MathF.Abs(gain) / 20f, 0.15f, isSack ? 0.82f : 0.7f)
        };

        float endZoneBoost = GetEndZoneExcitement(playEndPosition.Y);
        float carryoverStrength = Math.Clamp(
            (highlightLevel * (offenseSwing >= 0f ? 0.85f : 0.58f)) +
            (endZoneBoost * (offenseSwing >= 0f ? 0.6f : 0.25f)),
            0f,
            1f);

        _crowdMomentum = Math.Clamp((_crowdMomentum * 0.35f) + offenseSwing, -1f, 1f);
        _crowdCarryoverMomentum = Math.Clamp((_crowdCarryoverMomentum * 0.45f) + (offenseSwing * (0.55f + (endZoneBoost * 0.35f))), -1f, 1f);
        _crowdCarryoverBuzz = Math.Clamp(MathF.Max(_crowdCarryoverBuzz, carryoverStrength), 0f, 1f);
        _crowdSurge = Math.Clamp(MathF.Max(_crowdSurge, highlightLevel + (endZoneBoost * 0.18f)), 0f, 1f);
        TriggerHomeCrowdChant(result, gain, isSack, highlightLevel, offenseSwing, playEndPosition);
        _crowdReactionAge = 0f;
        _crowdReactionStrength = highlightLevel;
        _crowdReactionFieldY = Math.Clamp((playEndPosition.Y - Constants.EndZoneDepth) / 100f, 0f, 1f);
        _crowdReactionForHome = offenseSwing >= 0f;
    }

    private CrowdBackdropState BuildCrowdBackdropState()
    {
        float stageEnergy = _currentStage switch
        {
            SeasonStage.RegularSeason => 0.18f,
            SeasonStage.Playoff => 0.36f,
            SeasonStage.SuperBowl => 0.58f,
            _ => 0.18f
        };

        float scoreEnergy = Math.Clamp((_playManager.Score + _playManager.AwayScore) / 28f, 0f, 0.24f);
        float playProgressEnergy = Math.Clamp((_playManager.PlayNumber - 1) / 14f, 0f, 0.12f);
        float closeGameEnergy = Math.Abs(_playManager.Score - _playManager.AwayScore) switch
        {
            0 => 0.12f,
            <= 7 => 0.08f,
            _ => 0f
        };

        float effectiveSurge = Math.Clamp(MathF.Max(_crowdSurge, _liveCrowdSurge) + (_crowdCarryoverBuzz * 0.16f), 0f, 1f);
        float effectiveMomentum = Math.Clamp(_crowdMomentum + _liveCrowdMomentum, -1f, 1f);

        float overall = Math.Clamp(stageEnergy + scoreEnergy + playProgressEnergy + closeGameEnergy + (_crowdCarryoverBuzz * 0.12f) + (effectiveSurge * 0.32f), 0f, 1f);
        float homeEnergy = Math.Clamp(0.18f + (overall * 0.45f) + MathF.Max(0f, effectiveMomentum) * 0.6f - MathF.Max(0f, -effectiveMomentum) * 0.2f, 0f, 1f);
        float awayEnergy = Math.Clamp(0.18f + (overall * 0.45f) + MathF.Max(0f, -effectiveMomentum) * 0.6f - MathF.Max(0f, effectiveMomentum) * 0.2f, 0f, 1f);

        float chantStrength = 0f;
        if (_homeCrowdChantTimer > 0f && _homeCrowdChantDuration > 0f)
        {
            chantStrength = Math.Clamp(_homeCrowdChantTimer / _homeCrowdChantDuration, 0f, 1f);
        }

        float chantFieldX = Math.Clamp(_homeCrowdChantWorldPosition.X / Constants.FieldWidth, 0f, 1f);
        float chantFieldY = Math.Clamp((_homeCrowdChantWorldPosition.Y - Constants.EndZoneDepth) / 100f, 0f, 1f);

        return new CrowdBackdropState(homeEnergy, awayEnergy, overall, _homeCrowdChant, chantStrength, chantFieldX, chantFieldY,
            _crowdReactionAge, _crowdReactionStrength, _crowdReactionFieldY, _crowdReactionForHome, _crowdAnimationTime);
    }

    private void TriggerHomeCrowdChant(PlayResult result, float gain, bool isSack, float highlightLevel, float offenseSwing, Vector2 playEndPosition)
    {
        string chant = SelectHomeCrowdChant(result, gain, isSack, offenseSwing);
        if (string.IsNullOrWhiteSpace(chant))
        {
            return;
        }

        _homeCrowdChant = chant;
        _homeCrowdChantDuration = 2.2f + (highlightLevel * 1.2f);
        _homeCrowdChantTimer = _homeCrowdChantDuration;
        _homeCrowdChantWorldPosition = playEndPosition;
    }

    private void UpdateLiveCrowdState()
    {
        _liveCrowdMomentum = 0f;
        _liveCrowdSurge = 0f;

        if (_stateManager.State != GameState.PlayActive)
        {
            return;
        }

        float playLos = _ballController.PlayStartLos > 0f ? _ballController.PlayStartLos : _playManager.LineOfScrimmage;
        float endZonePulse = 0f;

        switch (_entities.Ball.State)
        {
            case BallState.HeldByReceiver when _entities.Ball.Holder != null:
            {
                float liveGain = _entities.Ball.Holder.Position.Y - playLos;
                endZonePulse = GetEndZoneExcitement(_entities.Ball.Holder.Position.Y);
                _liveCrowdMomentum = Math.Clamp(liveGain / 18f, 0f, 0.95f);
                _liveCrowdSurge = Math.Clamp((liveGain / 24f) + (endZonePulse * 0.35f), 0f, 1f);
                break;
            }

            case BallState.HeldByQB:
            {
                float scrambleGain = _entities.Qb.Position.Y - playLos;
                if (_qbPastLos || scrambleGain >= 6f)
                {
                    endZonePulse = GetEndZoneExcitement(_entities.Qb.Position.Y);
                    _liveCrowdMomentum = Math.Clamp(scrambleGain / 22f, 0f, 0.72f);
                    _liveCrowdSurge = Math.Clamp((scrambleGain / 28f) + (endZonePulse * 0.22f), 0f, 0.82f);
                }
                break;
            }

            case BallState.InAir when _ballController.PassAttemptedThisPlay:
            {
                float airGain = _entities.Ball.Position.Y - playLos;
                if (airGain >= 10f)
                {
                    float flightProgress = _entities.Ball.GetFlightProgress();
                    endZonePulse = GetEndZoneExcitement(_entities.Ball.Position.Y);
                    _liveCrowdMomentum = Math.Clamp(airGain / 30f, 0f, 0.8f);
                    _liveCrowdSurge = Math.Clamp((airGain / 36f) + (flightProgress * 0.28f) + (endZonePulse * 0.2f), 0f, 0.92f);
                }
                break;
            }
        }

        if (_liveCrowdSurge > 0f)
        {
            _liveCrowdSurge = Math.Clamp(_liveCrowdSurge + (endZonePulse * 0.1f), 0f, 1f);
        }
    }

    private float GetSituationalCrowdFloor()
    {
        float redZoneBuzz = Math.Clamp((_playManager.LineOfScrimmage - (FieldGeometry.OpponentGoalLine - 20f)) / 20f, 0f, 1f) * 0.34f;
        float goalToGoBuzz = Math.Clamp((_playManager.LineOfScrimmage - (FieldGeometry.OpponentGoalLine - 8f)) / 8f, 0f, 1f) * 0.24f;
        float scorePressureBuzz = (_playManager.Score >= 14 || _playManager.AwayScore >= 14) ? 0.05f : 0f;
        return Math.Clamp(redZoneBuzz + goalToGoBuzz + scorePressureBuzz, 0f, 0.6f);
    }

    private static float GetEndZoneExcitement(float worldY)
    {
        return Math.Clamp((worldY - (FieldGeometry.OpponentGoalLine - 20f)) / 20f, 0f, 1f);
    }

    private string SelectHomeCrowdChant(PlayResult result, float gain, bool isSack, float offenseSwing)
    {
        int variant = (_playManager.PlayNumber + _playManager.Score + _playManager.AwayScore) % 3;

        if (result.Outcome == PlayOutcome.Touchdown)
        {
            return variant switch
            {
                0 => "LET'S GO!",
                1 => "YEAH!",
                _ => "TOUCHDOWN!"
            };
        }

        if (result.Outcome == PlayOutcome.Interception || result.Outcome == PlayOutcome.Turnover || result.Outcome == PlayOutcome.Safety)
        {
            return variant switch
            {
                0 => "BOOO!",
                1 => "UGH!",
                _ => "NOOO!"
            };
        }

        if (isSack)
        {
            return variant switch
            {
                0 => "BOOO!",
                1 => "WAKE UP!",
                _ => "COME ON!"
            };
        }

        if (gain >= 18f)
        {
            return variant switch
            {
                0 => "YAY!",
                1 => "LET'S GO!",
                _ => "BIG PLAY!"
            };
        }

        if (gain >= 8f || offenseSwing > 0.25f)
        {
            return variant switch
            {
                0 => "YEAH!",
                1 => "NICE!",
                _ => "LET'S GO!"
            };
        }

        if (result.Outcome is PlayOutcome.Incomplete or PlayOutcome.PassDefended)
        {
            return variant switch
            {
                0 => "AWW!",
                1 => "OOH!",
                _ => "COME ON!"
            };
        }

        if (gain <= -4f)
        {
            return variant switch
            {
                0 => "BOO!",
                1 => "UGH!",
                _ => "CMON!"
            };
        }

        return string.Empty;
    }

    private Vector2 GetPlayEndPosition()
    {
        Vector2 position = _entities.Ball.Holder?.Position ?? _entities.Ball.Position;

        return new Vector2(
            Math.Clamp(position.X, 0f, Constants.FieldWidth),
            Math.Clamp(position.Y, Constants.EndZoneDepth, Constants.EndZoneDepth + 100f));
    }

    private static float MoveTowards(float current, float target, float maxDelta)
    {
        if (MathF.Abs(target - current) <= maxDelta)
        {
            return target;
        }

        return current + (MathF.Sign(target - current) * maxDelta);
    }

    private bool TryEnterReplayFromState(GameState state)
    {
        if (!_input.IsReplayPressed())
        {
            return false;
        }

        return _replayStateHandler.TryEnterReplay(state, _replayClipStore, _replayPlayer, _stateManager);
    }

    private void ClampToField(Entity entity)
    {
        bool isCarrier = _entities.Ball.State switch
        {
            BallState.HeldByQB => entity == _entities.Qb,
            BallState.HeldByReceiver => entity == _entities.Ball.Holder,
            _ => false
        };

        float x = entity.Position.X;
        if (!isCarrier)
        {
            x = MathF.Max(0.5f, MathF.Min(Constants.FieldWidth - 0.5f, x));
        }

        float y = MathF.Max(0.5f, MathF.Min(Constants.FieldLength - 0.5f, entity.Position.Y));
        entity.Position = new Vector2(x, y);
    }

    private GameStatsSnapshot BuildStatsSnapshot()
    {
        return _statsTracker.BuildSnapshot();
    }

    private bool CanRestartCurrentSession()
    {
        return _stateManager.State is not GameState.MainMenu and not GameState.PlayerNameEntry and not GameState.NameConflict;
    }

    private void BeginPlayerNameEntry(bool postSeasonSaveMode)
    {
        _isPostSeasonNameEntry = postSeasonSaveMode;
        _nameInput = postSeasonSaveMode
            ? string.Empty
            : string.IsNullOrWhiteSpace(_playerName)
                ? string.Empty
                : _playerName;
        _pendingPlayerName = string.Empty;
        _nameEntryMessage = postSeasonSaveMode ? "Enter your name to save this season score." : string.Empty;
        float seasonScore = postSeasonSaveMode ? _seasonSummary.ComputeDominanceScore() : 0f;
        _leaderboardSummary = _playerRecordStore.BuildSummary(_playerName, seasonScore);
        _stateManager.SetState(GameState.PlayerNameEntry);
    }

    private LeaderboardSummary BuildMenuLeaderboardSummary()
    {
        return _playerRecordStore.BuildSummary(_playerName, 0f);
    }

    private void StartSeasonForPlayer(string playerName)
    {
        ClearNameEntryState();
        _playerName = playerName;
        _nameInput = playerName;
        ResetSeasonProgress();
        _leaderboardSummary = _playerRecordStore.BuildSummary(playerName, 0f);
        StartFreshGame();
    }

    private void StartSeasonFromMenu()
    {
        ClearNameEntryState();
        _playerName = string.Empty;
        ResetSeasonProgress();
        _leaderboardSummary = LeaderboardSummary.Empty;
        StartFreshGame();
    }

    private bool TrySaveSeasonLeaderboard()
    {
        if (string.IsNullOrWhiteSpace(_playerName))
        {
            return false;
        }

        float dominanceScore = _seasonSummary.ComputeDominanceScore();
        string scoreHistory = _seasonSummary.BuildThreeStageScoreHistory();
        string scoreDetails = _seasonSummary.BuildDominanceScoreDetails();
        return _playerRecordStore.TrySaveSeasonResult(_playerName, _offensiveTeam.Name, scoreHistory, scoreDetails, dominanceScore, out _leaderboardSummary);
    }

    private void ResetSeasonProgress()
    {
        _currentStage = SeasonStage.RegularSeason;
        _statsTracker.Reset();
        _seasonSummary.Reset();
    }

    private void ClearNameEntryState()
    {
        _isPostSeasonNameEntry = false;
        _nameInput = string.Empty;
        _pendingPlayerName = string.Empty;
        _nameEntryMessage = string.Empty;
    }

    private void ResetReplayPresentationState()
    {
        ResetPlayState();
        _drawingController.Fireworks.Clear();
    }

    private void ResetReplayState()
    {
        _replayPlayer.Unload();
        _replayClipStore.Clear();
    }

    private void StartFreshGame()
    {
        InitializeGame();
        _manualPlaySelection = false;
        _autoPlaySelectionDone = false;
    }

    internal void StartScenario(DriveStart start, string playId,
        OffensiveTeamAttributes offense, DefensiveTeamAttributes defense, SeasonStage stage = SeasonStage.RegularSeason)
    {
        start.Validate();
        _currentStage = stage;
        _stateManager.ClearPause();
        _statsTracker.Reset();
        _seasonSummary.Reset();
        _seasonSummary.SaveGameStart(_statsTracker.BuildSnapshot());
        _playManager.StartNewGame();
        _playManager.StartNewDrive(start);
        _playManager.EnsureSituationCallSheet();
        _playManager.SelectCatalogPlay(playId, _sessionRng);
        _offensiveTeam = offense;
        _defensiveTeam = defense;
        _defensiveMemory.Reset();
        ResetPlayState();
        ResetReplayState();
        SetupEntities();
        _manualPlaySelection = _autoPlaySelectionDone = true;
        _stateManager.SetState(GameState.PreSnap);
    }

    internal SessionSnapshot CaptureSnapshot() => new(
        _stateManager.State, _stateManager.IsPaused, _playManager.SelectedPlay.Id,
        _offensiveTeam.Name, _defensiveTeam.Name, _playManager.Down, _playManager.Distance,
        _playManager.LineOfScrimmage, _playManager.FirstDownLine, _playManager.Score, _playManager.AwayScore,
        _entities.Ball.State, _entities.Ball.Position, _entities.Ball.Holder?.Glyph,
        _coverageScheme, _blitzers.ToArray(), _playExecutionController.ExchangeStatus,
        _fieldGoal?.Phase, _fieldGoal?.Marker, _playManager.PlayRecords.LastOrDefault()?.Outcome,
        _playManager.PlayRecords.LastOrDefault()?.Gain, _lastPlayText, _statsTracker.BuildSnapshot(),
        _replayClipStore.Current?.Frames.Count ?? 0,
        new Entity[] { _entities.Qb }.Concat(_entities.Receivers).Concat(_entities.Blockers)
            .Concat(_entities.Defenders).Select(e => new ActorSnapshot(e.Glyph, e.Position, e.Velocity)).ToArray());
}
