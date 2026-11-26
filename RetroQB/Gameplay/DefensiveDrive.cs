using System.Numerics;
using RetroQB.AI;
using RetroQB.Entities;
using RetroQB.Gameplay.Controllers;
using RetroQB.Input;
using RetroQB.Gameplay.Replay;
using RetroQB.Gameplay.Defense;

namespace RetroQB.Gameplay;

/// <summary>Drive orchestration over the production controllers and match rules.</summary>
public sealed class DefensiveDrive
{
    private readonly Random _random;
    private readonly OffensiveCoordinator _coordinator;
    private readonly PlaySetupController _setup;
    private readonly ReceiverPriorityManager _priorities = new();
    private readonly OverlapResolver _overlap = new();
    private readonly TackleController _tackle;
    private readonly BallController _ball;
    private readonly QuarterbackAI _quarterback;
    private QuarterbackTrainingLog? _trainingLog;
    private string _trainingGameId = Guid.NewGuid().ToString("N");
    private string _trainingSource = "game";
    internal double DecisionBudgetMilliseconds
    {
        get => _quarterback.DecisionBudgetMilliseconds;
        set => _quarterback.DecisionBudgetMilliseconds = value;
    }

    internal void EnableDecisionTraining(QuarterbackTrainingLog log, string gameId,
        QuarterbackTransformer? model = null, bool offline = false)
    {
        _trainingLog = log;
        _trainingGameId = gameId;
        _trainingSource = "simulation";
        _quarterback.DecisionHistory = new();
        if (model != null) _quarterback.Model = model;
        if (offline) _quarterback.DecisionBudgetMilliseconds = double.PositiveInfinity;
    }
    private readonly BallCarrierAI _carrier = new();
    private readonly string? _fixedCall;
    private readonly bool _scriptedOffense;
    private readonly bool _fullMatch;
    private readonly IGameInput? _gameInput;
    public bool HumanOnDefense => Match.PossessionId != Match.User.Definition.Id;
    public string PreparedOffenseId { get; private set; } = "";
    public string ReceiverLabel(int index) => _priorities.GetPriorityLabel(index);
    private float _furthestY;
    private readonly int _defenseSeed;
    private readonly Dictionary<string, ResolvedDefensivePlay> _defensiveCalls = new();
    public ResolvedDefensivePlay SelectedDefense { get; private set; } = null!;
    public DefensiveEngineMode Engine { get; }
    public ResolvedDefensivePlan? CompiledPlan { get; private set; }
    public string? SelectionRejection { get; private set; }
    private readonly Dictionary<string, ResolvedDefensivePlan> _compiledCalls = new();
    private DefensePackage? _requestedPackage;
    private DefensiveFront _selectedFront;
    private readonly Dictionary<string, string> _unavailableCalls = new();
    public DefensiveCallSelection? CpuSelection { get; private set; }
    private DefensiveOutcomeTracker? _defenseOutcome;
    internal DefenderSlot? DesignatedDefender { get; private set; }
    public string PersonnelSelection => _requestedPackage?.ToString() ?? "Auto";
    public bool SupportsDefense(string id) => Engine == DefensiveEngineMode.Legacy || _compiledCalls.ContainsKey(id);
    public TimedMatch Timed { get; }
    public MatchState Match => Timed.Match;
    private readonly ReplayRecorder _recorder = new();
    private ReplayMatchContext? _replayContext;
    public ReplayClip? LastReplay { get; private set; }
    public ResolvedDefensivePlay? LastReplayDefense { get; private set; }
    public int LastReplayControlledIndex { get; private set; }
    public PlayManager Plays { get; } = new();
    public PlayExecutionController Execution { get; }
    public PlaySetupResult Actors { get; private set; } = null!;
    public bool Live => Match.ActivePlay != null;
    public bool Complete => Timed.Finished || !_fullMatch && (Match.PendingPossession != null || !HumanOnDefense);
    public float LiveSeconds { get; private set; }
    public float SecondsWithoutProgress { get; private set; }
    public int SteeringChanges => _carrier.SteeringChanges;
    public int Throws { get; private set; }
    public Defender Linebacker => Execution.Control.ControlledDefender(Actors.Defenders)
        ?? (Execution.Control.AutomateDefense ? new ControlContext(true).ControlledDefender(Actors.Defenders) : null)
        ?? throw new InvalidOperationException("No supported linebacker in the defensive personnel.");
    public PlayResolution? LastResult { get; private set; }
    public IEnumerable<Entity> Players => new Entity[] { Actors.Qb }.Concat(Actors.Receivers).Concat(Actors.Blockers).Concat(Actors.Defenders);

    public DefensiveDrive(IPlayerMovementInput input, int seed, DriveStart? start = null,
        string? fixedCall = null, bool scriptedOffense = false, double quarterSeconds = 180, TimedMatch? match = null,
        DefensiveEngineMode engine = DefensiveEngineMode.Legacy)
    {
#if !DEBUG
        if (engine is not (DefensiveEngineMode.Legacy or DefensiveEngineMode.Production))
            throw new NotSupportedException("Partial defense engines are available only in Debug builds.");
#endif
        Engine = engine;
        _random = new(seed); _coordinator = new(_random); _fixedCall = fixedCall; _scriptedOffense = scriptedOffense;
        _defenseSeed = seed;
        var user = TeamCatalog.Get("ballers"); var cpu = TeamCatalog.ForStage(SeasonStage.RegularSeason);
        _fullMatch = match != null; _gameInput = input as IGameInput;
        Timed = match ?? new(user, cpu, cpu.Id, start: start, quarterSeconds: quarterSeconds);
        _quarterback = new(Match.Opponent.Tendencies.ReadIntervalSeconds);
        _trainingLog = QuarterbackTrainingLog.Active;
        if (_trainingLog != null) _quarterback.DecisionHistory = new();
        _setup = new(new FormationFactory(), new DefenseFactory(), new DefensiveCoordinator(Match.User.DefensiveMemory), _random);
        _ball = new(_random, new ThrowingMechanics(), new StatisticsTracker(), _priorities);
        _tackle = new(_random, _overlap);
        Execution = new(input, new BlockingController()) { Control = new(true) };
        Prepare();
    }

    private float _pressureSeconds, _tightSeconds, _observationSeconds;
    public OffensiveCallContext OffensiveContext() => new(
        new(Match.Series.Down, Match.Series.Distance, Plays.LineOfScrimmage, Plays.FirstDownLine),
        Match.Offense.Score - Match.Defense.Score, Timed.Clock.RemainingSeconds,
        Timed.Clock.Quarter == Timed.Clock.RegulationPeriods || Timed.Clock.IsOvertime,
        Timed.Clock.IsOvertime, Timed.Clock.Timeouts(Match.Offense.Definition.Id));

    private void Prepare(bool retainOffensiveCall = false)
    {
        string? retained = retainOffensiveCall ? Plays.SelectedPlay.Id : null;
        Plays.StartNewDrive(Match.Series);
        Plays.RecommendationRoster = Match.Offense.OffensiveAttributes;
        Plays.RecommendationMemory = Match.Offense.OffenseStrategy;
        Plays.RecommendationContext = OffensiveContext;
        if (!HumanOnDefense && _fixedCall == null && !retainOffensiveCall)
            Plays.SetCallSheet(SituationalCallSheet.Build(Plays.Catalog,
                OffensiveContext(), Match.Offense.OffensiveAttributes,
                unchecked(_defenseSeed + Match.History.Count * 7919), Match.Offense.OffenseStrategy));
        Plays.SelectCatalogPlay(retained ?? _fixedCall ?? (HumanOnDefense
            ? _coordinator.Select(OffensiveContext(), Match.Offense.Tendencies, Match.Offense.OffensiveAttributes, Match.Offense.OffenseStrategy) : Plays.CallSheet.PassIds[0]), _random, rerollWildcard: retained == null);
        PrepareActors();
    }

    private void PrepareActors()
    {
        PreparedOffenseId = Match.PossessionId;
        Execution.Control = new(HumanOnDefense) { SelectedDefender = DesignatedDefender };
        var context = new DefensiveContext(Plays.LineOfScrimmage, Match.Series.Distance, Match.Series.Down,
            Match.Offense.Score, Match.Defense.Score, Match.Stage, Plays.FirstDownLine);
        var formation = new FormationFactory().CreateFormation(Plays.SelectedPlay, context.LineOfScrimmage, Match.Offense.OffensiveAttributes);
        if (Engine != DefensiveEngineMode.Legacy)
        {
            _compiledCalls.Clear();
            _unavailableCalls.Clear();
            var snapshot = OffensiveAlignmentSnapshot.From(formation, context.LineOfScrimmage);
            foreach (var call in DefensiveEngineCalls.For(Engine))
            try
            {
                _compiledCalls.Add(call.Id, DefensivePlanCompiler.Compile(snapshot, call, HumanOnDefense ? _requestedPackage : null,
                    resolutionSeed: unchecked(_defenseSeed + Match.History.Count * 7919),
                    adjustments: (Engine is DefensiveEngineMode.ManDevelopment or DefensiveEngineMode.ZoneDevelopment or DefensiveEngineMode.MatchDevelopment or DefensiveEngineMode.StrategyDevelopment) && call.Zone == SpotZoneFamily.None && call.Match == MatchFamily.None ? new(switchPairs: true) : null,
                    front: HumanOnDefense ? _selectedFront : DefensiveFront.Even));
            }
            catch (ArgumentException error) { _unavailableCalls[call.Id] = error.Message; }
            string chosen = HumanOnDefense && CompiledPlan != null && _compiledCalls.ContainsKey(CompiledPlan.RequestedCall.Id)
                ? CompiledPlan.RequestedCall.Id : "def.cover1";
            var selected = _compiledCalls[chosen];
            CpuSelection = null;
            if (Engine == DefensiveEngineMode.StrategyDevelopment && !HumanOnDefense)
            {
                // A dedicated per-play draw: browsing previews never consumes/re-rolls the stream.
                int choiceSeed = unchecked(_defenseSeed ^ (int)(Match.History.Count * 7919) ^ 0x4d37);
                foreach (char ch in Match.Defense.Definition.Id) choiceSeed = unchecked(choiceSeed * 31 + ch);
                var situation = new DefensiveCallContext(Match.Series.Down, Match.Series.Distance, Match.Series.OwnYardLine,
                    Match.Defense.Score - Match.Offense.Score, Timed.Clock.RemainingSeconds,
                    Timed.Clock.IsOvertime || Timed.Clock.Quarter == Timed.Clock.RegulationPeriods,
                    Timed.Clock.Timeouts(Match.Offense.Definition.Id), Timed.Clock.Timeouts(Match.Defense.Definition.Id));
                CpuSelection = DefensivePlaycaller.Select(snapshot, situation, Match.Defense.DefensiveAttributes,
                    Match.Defense.DefenseStrategy, selected.ResolutionSeed, new Random(choiceSeed).NextDouble());
                selected = CpuSelection.Plan;
            }
            ApplyCompiledPlan(selected, retainOffense: false);
            ResetActors(); return;
        }
        var visible = VisibleOffense.From(formation);
        _defensiveCalls.Clear();
        for (int i = 0; i < DefensivePlaybook.All.Count; i++)
        {
            var definition = DefensivePlaybook.All[i];
            _defensiveCalls.Add(definition.Id, DefensivePlayResolver.Resolve(definition, visible, context,
                Match.Defense.DefensiveAttributes, new Random(unchecked(_defenseSeed + Match.History.Count * 7919 + i * 101))));
        }
        SelectedDefense = _defensiveCalls[HumanOnDefense ? SelectedDefense?.Definition.Id ?? "def.cover3"
            : DefensivePlaybook.All[new Random(unchecked(_defenseSeed + Match.History.Count * 7919)).Next(DefensivePlaybook.All.Count)].Id];
        Actors = _setup.SetupPlay(Plays.SelectedPlay, context.LineOfScrimmage, SelectedDefense,
            Match.Offense.OffensiveAttributes, Match.Defense.DefensiveAttributes);
        ResetActors();
    }

    private void ResetActors()
    {
        Execution.Reset(); _quarterback.Reset(); _carrier.Reset(); _tackle.Reset();
        _ball.Reset(Plays.LineOfScrimmage); _priorities.AssignPriorities(Actors.Receivers);
        _pressureSeconds = _tightSeconds = _observationSeconds = 0;
        LiveSeconds = SecondsWithoutProgress = 0; _furthestY = Actors.Qb.Position.Y;
    }

    public IReadOnlyList<DefensivePlayDefinition> Calls => DefensivePlaybook.ForEngine(Engine);

    internal ResolvedDefensivePlan? PreviewPlan(string id) => _compiledCalls.GetValueOrDefault(id);
    internal ResolvedDefensivePlay? PreviewLegacyDefense(string id) => _defensiveCalls.GetValueOrDefault(id);

    private ResolvedDefensivePlan? _situationalSource;
    private ResolvedDefensivePlan? _goalLinePreview, _preventPreview;

    internal ResolvedDefensivePlan? PreviewSituationalDefense(bool goalLine)
    {
        if (CompiledPlan is not { } prior) return null;
        if (!ReferenceEquals(_situationalSource, prior))
        {
            _situationalSource = prior;
            _goalLinePreview = Compile(true);
            _preventPreview = Compile(false);
        }
        return goalLine ? _goalLinePreview : _preventPreview;

        ResolvedDefensivePlan? Compile(bool shortYardage)
        {
            try
            {
                return DefensivePlanCompiler.Compile(prior.Offense, DefensiveCallDefinition.Get(shortYardage ? "def.cover1" : "def.cover4"),
                    shortYardage ? DefensePackage.Base : DefensePackage.Dime, prior.ResolutionSeed,
                    front: shortYardage ? DefensiveFront.ShortYardage : DefensiveFront.Wide);
            }
            catch (ArgumentException) { return null; }
        }
    }

    internal bool SelectSituationalDefense(bool goalLine)
    {
        if (!HumanOnDefense || Live || LastResult != null || Complete || PreviewSituationalDefense(goalLine) is not { } plan)
            return false;
        ApplyCompiledPlan(plan, retainOffense: true);
        SelectedDefense = new(SelectedDefense.Definition with { Name = goalLine ? "Goal Line Stand" : "Hail Mary Prevent" },
            SelectedDefense.Assignments);
        return true;
    }

    public bool SelectDefense(string id)
    {
        if (Live || Complete || LastResult != null || !HumanOnDefense) return false;
        if (Engine != DefensiveEngineMode.Legacy)
        {
            if (!_compiledCalls.TryGetValue(id, out var plan)) { SelectionRejection = _unavailableCalls.GetValueOrDefault(id) ?? "This call is unavailable in the selected development engine."; return false; }
            ApplyCompiledPlan(plan, retainOffense: true); return true;
        }
        SelectedDefense = _defensiveCalls[id];
        // Keep the offensive actors, offensive call and all clocks intact while browsing.
        var defenders = SelectedDefense.CreateDefense(Match.Defense.DefensiveAttributes);
        Actors = new(Actors.Qb, Actors.Ball, Actors.Receivers, Actors.Blockers, defenders.Defenders,
            defenders.UsesZoneResponsibilities, defenders.IsUnderneathManCoverage, defenders.Blitzers, defenders.Scheme);
        return true;
    }

    internal void FlipOffensiveFormationForDevelopment()
    {
        if (Live) throw new InvalidOperationException("Cannot recompile after snap.");
        Plays.FlipSelectedPlay(); PrepareActors();
    }

    private void ApplyCompiledPlan(ResolvedDefensivePlan plan, bool retainOffense)
    {
        var setup = _setup.SetupCompiledPlay(Plays.SelectedPlay, plan, Match.Offense.OffensiveAttributes, Match.Defense.DefensiveAttributes);
        if (retainOffense)
        {
            var defenders = setup.Defenders;
            if (Actors.Defenders.Select(d => d.Slot).Order().SequenceEqual(defenders.Select(d => d.Slot).Order()))
            {
                defenders = Actors.Defenders;
                foreach (var actor in defenders)
                {
                    var job = plan.Assignments.Single(a => a.ActorId == actor.Slot);
                    actor.SetAlignment(job.Alignment); actor.Velocity = Vector2.Zero;
                    actor.IsRusher = job.Pass is RushResponsibility;
                    actor.CoverageReceiverIndex = (job.Pass as ManResponsibility)?.Target.Value ?? (job.Pass as MatchResponsibility)?.Provisional?.Value ?? -1;
                }
            }
            setup = new(Actors.Qb, Actors.Ball, Actors.Receivers, Actors.Blockers, defenders,
                setup.UsesZoneResponsibilities, setup.IsUnderneathManCoverage, setup.Blitzers, setup.CoverageScheme);
        }
        Actors = setup; CompiledPlan = plan; SelectionRejection = null;
        Execution.DefenseRuntime = new(plan);
        SelectedDefense = DefensivePlanPresentation.Project(plan, Actors.Defenders);
    }

    public bool SelectManAdjustments(ManCoverageAdjustments adjustments)
    {
        if (Engine is not (DefensiveEngineMode.ManDevelopment or DefensiveEngineMode.ZoneDevelopment or DefensiveEngineMode.MatchDevelopment or DefensiveEngineMode.StrategyDevelopment) || Live || LastResult != null || Complete || CompiledPlan == null) return false;
        try
        {
            var plan = DefensivePlanCompiler.Compile(CompiledPlan.Offense, CompiledPlan.Call, CompiledPlan.Package, CompiledPlan.ResolutionSeed, adjustments, CompiledPlan.Pressure.Selection, CompiledPlan.Front);
            ApplyCompiledPlan(plan, retainOffense: true); return true;
        }
        catch (ArgumentException error) { SelectionRejection = error.Message; return false; }
    }

    public bool SelectPressure(PressureSelection selection)
        => HumanOnDefense && SelectCompiledPressureForDevelopment(selection);

    internal bool SelectCompiledPressureForDevelopment(PressureSelection selection)
    {
        if (Engine == DefensiveEngineMode.Legacy || Live || LastResult != null || Complete || CompiledPlan == null) return false;
        try
        {
            var plan = DefensivePlanCompiler.Compile(CompiledPlan.Offense, CompiledPlan.Call, CompiledPlan.Package,
                CompiledPlan.ResolutionSeed, CompiledPlan.Adjustments, selection, CompiledPlan.Front);
            ApplyCompiledPlan(plan, retainOffense: true); return true;
        }
        catch (ArgumentException error) { SelectionRejection = error.Message; return false; }
        catch (InvalidOperationException error) { SelectionRejection = error.Message; return false; }
    }

    public bool FlipPressure()
    {
        if (CompiledPlan == null || Live || LastResult != null || Complete || !HumanOnDefense) return false;
        if (CompiledPlan.Pressure.Selection.Kind == PressureKind.Base)
        {
            SelectionRejection = "Four-man rush has no pressure side. Choose a pressure variant with E first.";
            return false;
        }
        return SelectPressure(CompiledPlan.Pressure.Selection.Flip());
    }

    public bool CyclePressure(int step)
    {
        if (CompiledPlan == null || Live || LastResult != null || Complete || !HumanOnDefense || step == 0) return false;
        var variants = PressureVariants.Available(CompiledPlan, Match.Defense.DefensiveAttributes);
        if (variants.Count < 2)
        {
            SelectionRejection = CompiledPlan.Front != DefensiveFront.Even
                ? "Pressure variants require the Even front. Use W to select Even first."
                : "This call has no other pressure variant. Choose Cover 1, Cover 3, or Edge Blitz first.";
            return false;
        }
        int current = variants.ToList().FindIndex(v => v == CompiledPlan.Pressure.Selection);
        return SelectPressure(variants[(Math.Max(0, current) + Math.Sign(step) + variants.Count) % variants.Count]);
    }

    public bool SelectFormation(DefensePackage? package, DefensiveFront front)
        => HumanOnDefense && SelectFormationForDevelopment(package, front);

    internal bool SelectFormationForDevelopment(DefensePackage? package, DefensiveFront front)
    {
        if (Engine == DefensiveEngineMode.Legacy || Live || Complete || LastResult != null || CompiledPlan == null) return false;
        try
        {
            var prior = CompiledPlan;
            var selected = DefensivePlanCompiler.Compile(prior.Offense, prior.RequestedCall, package, prior.ResolutionSeed,
                prior.RequestedCall.Match == MatchFamily.None ? prior.Adjustments : null, prior.Pressure.Selection, front);
            var available = new Dictionary<string, ResolvedDefensivePlan>(); var rejected = new Dictionary<string, string>();
            foreach (var call in DefensiveEngineCalls.For(Engine))
            {
                try { available[call.Id] = DefensivePlanCompiler.Compile(prior.Offense, call, package, prior.ResolutionSeed,
                    call.Match == MatchFamily.None && call.Zone == SpotZoneFamily.None ? new(switchPairs: true) : null, front: front); }
                catch (ArgumentException error) { rejected[call.Id] = error.Message; }
            }
            ApplyCompiledPlan(selected, retainOffense: true);
            _compiledCalls.Clear(); foreach (var pair in available) _compiledCalls.Add(pair.Key, pair.Value);
            _unavailableCalls.Clear(); foreach (var pair in rejected) _unavailableCalls.Add(pair.Key, pair.Value);
            if (HumanOnDefense) { _requestedPackage = package; _selectedFront = front; }
            return true;
        }
        catch (ArgumentException error) { SelectionRejection = error.Message; return false; }
        catch (InvalidOperationException error) { SelectionRejection = error.Message; return false; }
    }

    public bool CyclePersonnel()
    {
        DefensePackage? next = _requestedPackage switch { null => DefensePackage.Base, DefensePackage.Base => DefensePackage.Nickel,
            DefensePackage.Nickel => DefensePackage.Dime, _ => null };
        return CompiledPlan != null && SelectFormation(next, CompiledPlan.Front);
    }

    public bool CycleFront() => CompiledPlan != null && SelectFormation(_requestedPackage,
        (DefensiveFront)(((int)CompiledPlan.Front + 1) % Enum.GetValues<DefensiveFront>().Length));

    internal bool SelectCompiledDefenseForDevelopment(string id)
    {
        if (Engine == DefensiveEngineMode.Legacy || Live || !_compiledCalls.TryGetValue(id, out var plan)) return false;
        ApplyCompiledPlan(plan, retainOffense: true); return true;
    }

    public bool SelectOffense(int index, bool run = false, bool flip = false)
    {
        if (HumanOnDefense || Live || Complete || LastResult != null) return false;
        bool selected = flip || (run ? Plays.SelectRunPlay(index, _random) : Plays.SelectPassPlay(index, _random));
        if (!selected) return false;
        if (flip) Plays.FlipSelectedPlay();
        PrepareActors();
        return true;
    }

    public bool SelectOffenseById(string id, bool flipped)
    {
        if (HumanOnDefense || Live || Complete || LastResult != null) return false;
        Plays.SelectCatalogPlay(id, _random, rerollWildcard: false);
        if (Plays.SelectedPlay.IsFlipped != flipped) Plays.FlipSelectedPlay();
        PrepareActors(); return true;
    }

    public void Restart()
    {
        DesignatedDefender = null;
        _trainingGameId = Guid.NewGuid().ToString("N");
        Timed.Restart(); LastResult = null; LastReplay = null; LastReplayDefense = null; Throws = 0;
        Plays.StartNewGame(); LastReplayControlledIndex = -1;
        SelectedDefense = null!; CompiledPlan = null; _requestedPackage = null; _selectedFront = DefensiveFront.Even; Prepare();
    }

    internal void PrepareSpecialTeams() { Prepare(); LastResult = null; }

    public PlayResolution ResolveSpecial(PlayEndReason reason, float spot, KickReturnResult? kickReturn = null)
    {
        LastResult = Timed.Resolve(new(Match.ActivePlay!.Id, Match.ActivePlay.OffenseId, reason, spot,
            reason == PlayEndReason.Kneel ? new(Rush: RushingRole.Quarterback) : null, KickReturn: kickReturn));
        RestoreDesignatedDefender();
        return LastResult;
    }

    internal bool SwitchDefender()
    {
        if (Complete || LastResult != null || Timed.Clock.Suspension != ClockSuspension.None
            || Timed.Clock.Phase is not (ClockPhase.PreSnap or ClockPhase.LivePlay))
            return false;

        var defenders = Actors.Defenders;
        var current = Execution.Control.ControlledDefender(defenders);
        if (current == null || defenders.Count < 2) return false;

        if (Live)
        {
            var ballPosition = Actors.Ball.Holder?.Position ?? Actors.Ball.Position;
            var next = defenders.Where(d => d != current).MinBy(d => Vector2.DistanceSquared(d.Position, ballPosition))!;
            Execution.Control = Execution.Control with { SelectedDefender = next.Slot };
        }
        else
        {
            DesignatedDefender = defenders[(defenders.IndexOf(current) + 1) % defenders.Count].Slot;
            RestoreDesignatedDefender();
        }
        return true;
    }

    private void RestoreDesignatedDefender()
        => Execution.Control = Execution.Control with { SelectedDefender = DesignatedDefender };

    public bool Snap()
    {
        if (Live || Complete) return false;
        if (Timed.Advance(0, Plays.SelectedPlay.Id) == null) return false;
        Plays.StartPlay(recordStrategy: false); LastResult = null;
        _defenseOutcome = CompiledPlan == null ? null : new(CompiledPlan, Match.Defense.Definition.Id);
        Match.Defense.RecordCall(SelectedDefense.Definition.Id);
        _recorder.Begin(Match.History.Count + 1);
        var controlled = Execution.Control.ControlledDefender(Actors.Defenders);
        _replayContext = new(Match.PossessionId, Match.Defense.Definition.Id, Match.Stage, Timed.Clock.Snapshot(),
            Match.User.Score, Match.Opponent.Score, Match.User.Definition.Id, Match.Opponent.Definition.Id,
            controlled?.Slot, controlled == null ? -1 : Actors.Defenders.IndexOf(controlled), SelectedDefense, Plays.SelectedPlay.Name)
            { CompiledPlan = CompiledPlan, CpuSelection = CpuSelection, DefensiveRuntimeVersion = Execution.DefenseRuntime == null ? null : DefensiveRuntime.Version };
        CaptureReplay(0);
        return true;
    }

    public bool Continue()
    {
        if (Live || Complete || LastResult == null && Timed.Clock.Phase != ClockPhase.PeriodBreak) return false;
        if (!Timed.Continue()) return false;
        Prepare(); LastResult = null; return true;
    }

    public void AdvancePreSnap(double dt)
    {
        if (Live || Complete || LastResult != null) return;
        var before = Match.Series;
        string possession = Match.PossessionId;
        Timed.Advance(dt);
        if (Complete) return;
        if (!_fullMatch && Timed.Clock.Phase == ClockPhase.PeriodBreak) Timed.Continue();
        if (before != Match.Series || possession != Match.PossessionId) Prepare(retainOffensiveCall: possession == Match.PossessionId);
    }

    public void Update(float dt)
    {
        if (!float.IsFinite(dt) || dt < 0) throw new ArgumentOutOfRangeException(nameof(dt));
        if (!Live || Timed.Clock.Suspension != ClockSuspension.None) return;
        Timed.Advance(dt);
        LiveSeconds += dt;
        bool past = Actors.Qb.Position.Y > Plays.LineOfScrimmage + .1f;
        OffensiveIntent intent;
        if (Actors.Ball.State == BallState.HeldByReceiver && Actors.Ball.Holder is Receiver receiver)
        {
            var threats = Actors.Defenders.Select(d => d.Position).ToArray();
            var blocks = Actors.Blockers.Select(b => b.Position).ToArray();
            intent = new(Plays.SelectedPlay.RunPlan is { } run
                ? _carrier.DecideRun(receiver.Position, threats, blocks, run.At(Plays.LineOfScrimmage), dt)
                : _carrier.Decide(receiver.Position, threats, blocks, null, dt), true);
        }
        else if (Plays.SelectedPlay.Family == PlayType.Run)
            intent = new(Execution.Backfield.Phase == BackfieldPhase.Aborted ? Vector2.UnitY : Vector2.Zero);
        else if (_scriptedOffense)
            intent = new(Vector2.Zero, ReceiverIndex: LiveSeconds >= 1 ? _priorities.GetFirstReceiverIndex() : null);
        else if (HumanOnDefense && Actors.Ball.State == BallState.HeldByQB)
        {
            var reads = Plays.SelectedPlay.Reads.Select(read =>
            {
                var r = Actors.Receivers.Single(r => r.Slot == read.Slot);
                return new ReceiverRead(r.Index, r.Position, r.Velocity, r.Eligible, r.IsBlocking,
                    Plays.SelectedPlay.Screen?.Target == read.Slot ? -10 : r.RouteDefinition == null ? 2 : 0,
                    LiveSeconds >= read.EarliestSeconds && r.RouteState.StepIndex >= read.AfterStep, read.Checkdown);
            }).ToArray();
            // The authored fake must start before any throw is considered.
            bool ready = Execution.Backfield.AllowsThrow
                && (Plays.SelectedPlay.Backfield.Action != BackfieldAction.PlayAction || LiveSeconds > dt);
            intent = _quarterback.Decide(new(Actors.Qb.Position, Plays.LineOfScrimmage, ready, reads,
                Actors.Defenders.Select(d => d.Position).ToArray(),
                Actors.Defenders.Select(d => new DefenderRead(d.Position, d.Velocity, d.IsBeingBlocked)).ToArray(),
                Math.Clamp(Constants.BallMaxSpeed * Match.Offense.OffensiveAttributes.GetQbArmStrengthMultiplier(),
                    Constants.BallMinSpeed, Constants.BallMaxSpeed * Constants.QbArmStrengthMax))
            {
                Down = Match.Series.Down,
                FirstDownLine = Plays.FirstDownLine
            }, dt);
        }
        else intent = new(Vector2.Zero);
        if (Plays.SelectedPlay.Family == PlayType.Pass && Actors.Ball.State == BallState.HeldByQB)
        {
            _observationSeconds += dt;
            if (Actors.Defenders.Any(d => !d.IsBeingBlocked && Vector2.Distance(d.Position, Actors.Qb.Position) < 6)) _pressureSeconds += dt;
            var eligible = Actors.Receivers.Where(r => r.Eligible && !r.IsBlocking).ToArray();
            if (eligible.Length > 0) _tightSeconds += dt * eligible.Count(r => Actors.Defenders.Any(d => Vector2.Distance(d.Position, r.Position) < 3)) / eligible.Length;
        }
        Execution.CpuIntent = intent;
        Execution.UpdatePlay(Actors.Qb, Actors.Ball, Actors.Receivers, Actors.Defenders, Actors.Blockers,
            Plays, past, Actors.UsesZoneResponsibilities, Actors.IsUnderneathManCoverage, Clamp, dt);
        _overlap.ResolveOverlaps(Actors.Qb, Actors.Ball, Actors.Receivers, Actors.Blockers, Actors.Defenders,
            Plays.LineOfScrimmage, Clamp, Execution.Backfield);
        _ball.Update(Actors.Ball, Actors.Qb, Actors.Receivers, Actors.Defenders,
            Match.Offense.OffensiveAttributes, Match.Defense.DefensiveAttributes, Plays.SelectedReceiver, dt);
        if (_ball.LastTerminal is { } flight) { Finish(flight); return; }
        _tackle.CheckTackleOrScore(Actors.Ball, Actors.Qb, Actors.Defenders, Match.Offense.OffensiveAttributes, Clamp, Plays.LineOfScrimmage);
        if (_tackle.LastTerminal is { } contact) { Finish(contact); return; }
        if (!HumanOnDefense && Execution.Backfield.AllowsThrow)
            _ball.HandleThrowInput(Actors.Ball, Actors.Qb, Actors.Receivers, Actors.Defenders, Plays,
                Match.Offense.OffensiveAttributes, past, _gameInput?.GetThrowTarget());
        if (HumanOnDefense && intent.ReceiverIndex is { } target && _ball.TryThrow(target, Actors.Ball, Actors.Qb, Actors.Receivers,
            Actors.Defenders, Plays, Match.Offense.OffensiveAttributes, Execution.Backfield.AllowsThrow))
        {
            Throws++;
            if (_quarterback.DecisionHistory?.LastOrDefault() is { } decision && decision.SelectedReceiver == target)
                decision.ThrowExecuted = true;
        }
        if (HumanOnDefense && intent.ThrowAway && _ball.TryThrowAway(Actors.Ball, Actors.Qb, Plays,
            Match.Offense.OffensiveAttributes, Execution.Backfield.AllowsThrow)) Throws++;
        foreach (var actor in Players) actor.Animation.Update(dt, actor.Velocity);
        CaptureReplay(dt);
        float y = Actors.Ball.Holder?.Position.Y ?? Actors.Ball.Position.Y;
        if (y > _furthestY + .25f) { _furthestY = y; SecondsWithoutProgress = 0; }
        else SecondsWithoutProgress += dt;
    }

    private void Finish(PlayContact contact)
    {
        Execution.Design.Stop();
        Execution.DefenseRuntime?.Stop();
        ReceiverSlot? target = _ball.PassCatcher?.Slot ?? _ball.ThrowTargetSlot;
        var stats = new OffensivePlayStats(_ball.PassAttemptedThisPlay, _ball.PassCompletedThisPlay, target,
            _ball.PassAttemptedThisPlay || contact.Reason == PlayEndReason.Sack ? RushingRole.None
                : Actors.Ball.Holder is Receiver ? RushingRole.RunningBack : RushingRole.Quarterback);
        CaptureReplay(0);
        LastReplayDefense = SelectedDefense;
        var controlled = Execution.Control.ControlledDefender(Actors.Defenders);
        LastReplayControlledIndex = controlled == null ? -1 : Actors.Defenders.IndexOf(controlled);
        var observedOffense = Match.Offense;
        long observedPlay = Match.ActivePlay!.Id;
        LastResult = Timed.Resolve(contact.ToEvent(Match.ActivePlay!, stats, Actors.CoverageScheme) with
            { ControlledDefender = controlled?.Slot, DefenseOutcome = _defenseOutcome?.Complete() });
        RestoreDesignatedDefender();
        if (_trainingLog != null && _quarterback.DecisionHistory is { Count: > 0 } history)
        {
            var start = Match.StartOf(observedPlay);
            _trainingLog.TryRecord(new(1, _trainingGameId, observedPlay, _quarterback.Model.ModelId,
                _trainingSource, _defenseSeed, start.OffenseId, Match.Other(start.OffenseId).Definition.Id,
                start.CallId, start.Series.Down, start.Series.Distance, start.Series.OwnYardLine,
                contact.Reason.ToString(), LastResult.Gain, stats.Completion,
                LastResult.Gain >= start.Series.Distance || contact.Reason == PlayEndReason.Touchdown, history.ToArray()));
        }
        if (_observationSeconds > 0)
            observedOffense.OffenseStrategy.ObserveCompleted(observedPlay, _pressureSeconds / _observationSeconds, _tightSeconds / _observationSeconds);
        LastReplay = _recorder.FinalizeClip(contact.Reason switch
        {
            PlayEndReason.Touchdown => PlayOutcome.Touchdown, PlayEndReason.Interception => PlayOutcome.Interception,
            PlayEndReason.Incomplete => PlayOutcome.Incomplete, PlayEndReason.PassDefended => PlayOutcome.PassDefended,
            PlayEndReason.Safety => PlayOutcome.Safety, _ => PlayOutcome.Tackle
        });
        if (LastReplay != null) LastReplay.MatchContext = _replayContext;
    }

    private void CaptureReplay(float dt)
    {
        var controlled = Execution.Control.ControlledDefender(Actors.Defenders);
        if (Execution.DefenseRuntime?.Current is { } frame)
            _defenseOutcome?.Observe(frame, Actors.Ball.State, controlled?.Slot);
        _recorder.Capture(Actors.Qb, Actors.Ball, Actors.Receivers, Actors.Blockers, Actors.Defenders,
            Plays.LineOfScrimmage, Plays.FirstDownLine, dt, Plays.Down, Execution.DefenseRuntime?.Current, controlled);
    }

    private void Clamp(Entity actor)
    {
        if (Engine != DefensiveEngineMode.Legacy && actor is Defender) { actor.Position = DefenderMotor.Clamp(actor.Position); return; }
        bool carrier = Actors.Ball.State == BallState.HeldByQB ? actor == Actors.Qb : actor == Actors.Ball.Holder;
        actor.Position = new(carrier ? actor.Position.X : Math.Clamp(actor.Position.X, .5f, Constants.FieldWidth - .5f),
            Math.Clamp(actor.Position.Y, .5f, Constants.FieldLength - .5f));
    }
}
