using RetroQB.AI;
using RetroQB.Input;
using RetroQB.Gameplay.Replay;

namespace RetroQB.Gameplay;

public sealed record MatchInput(int? Call = null, int? Run = null, bool Ready = false, bool Kick = false,
    bool Punt = false, bool Kneel = false, bool Flip = false, bool Timeout = false, bool Pause = false,
    bool Replay = false, bool Restart = false, bool Focused = true, bool Statistics = false, int SummaryScroll = 0, int DefensiveVariantStep = 0, bool DefensivePersonnel = false, bool DefensiveFront = false,
    BrowserInput? Browser = null, bool BlockJump = false, bool SwitchDefender = false);

/// <summary>Both possessions share the same actors, contact detection, clock and exactly-once resolver.</summary>
public sealed class FullMatchSession
{
    private readonly Random _random;
    private readonly IGameInput _input;
    private double _presentation, _actionSeconds;
    private bool _cpuKickGood;
    public DefensiveDrive Drive { get; }
    public PlaybookBrowser Browser { get; }
    public int? DefensiveBrowserCursor { get; private set; }
    public KickDefenseCall? SelectedKickDefense { get; private set; }
    internal bool UserDefendingKick => Action == MatchAction.FieldGoal ? HumanOnDefense : SpecialTeams != null && UserReceivingKick;
    internal IReadOnlyList<KickDefenseCall> KickDefenseCalls => Action switch
    {
        MatchAction.FieldGoal => [KickDefenseCall.FieldGoalBlock, KickDefenseCall.SafeRush],
        MatchAction.Punt => [KickDefenseCall.ReturnLeft, KickDefenseCall.ReturnRight, KickDefenseCall.PuntBlock],
        MatchAction.Kickoff => [KickDefenseCall.ReturnLeft, KickDefenseCall.ReturnRight],
        _ => []
    };
    internal bool SituationalDefenseAvailable => Drive.CompiledPlan != null;
    internal int? SuggestedSituation => Match.Series.OwnYardLine >= 99 && Drive.PreviewSituationalDefense(true) != null
        ? Drive.Calls.Count + 1
        : Match.Series.OwnYardLine < 90 && Clock.Quarter is 2 or 4 && Clock.RemainingSeconds <= 8
            && Drive.PreviewSituationalDefense(false) != null ? Drive.Calls.Count : null;
    internal DefensivePlayDefinition SuggestedDefense
    {
        get
        {
            float distance = Match.Series.Distance;
            string preferred = Match.Series.Down >= 3 && distance <= 3 ? "def.edge"
                : distance <= 3 ? "def.cover1" : distance >= 8 ? "def.cover4" : "def.cover3";
            return Drive.Calls.FirstOrDefault(call => call.Id == preferred && Drive.SupportsDefense(call.Id))
                ?? Drive.Calls.First(call => Drive.SupportsDefense(call.Id));
        }
    }
    internal IEnumerable<int> DefensiveBrowserOrder
    {
        get
        {
            string suggestion = SuggestedDefense.Id;
            int? situation = SuggestedSituation;
            int regular = Drive.Calls.Count;
            return Enumerable.Range(0, regular + (SituationalDefenseAvailable ? 2 : 0))
                .OrderBy(i => i == situation ? 0 : i < regular && Drive.Calls[i].Id == suggestion ? 1
                    : i < regular && !Drive.SupportsDefense(Drive.Calls[i].Id) ? 3 : 2);
        }
    }
    public TimedMatch Timed => Drive.Timed;
    public MatchClock Clock => Timed.Clock;
    public MatchState Match => Timed.Match;
    public ReplayPlayer Replay { get; } = new();
    public MatchAction Action { get; private set; }
    public FieldGoalAttempt? Kick { get; private set; }
    public SpecialTeamsPlay? SpecialTeams { get; private set; }
    public bool UserReceivingKick => Drive.PreparedOffenseId != Match.User.Definition.Id;
    public double SnapRemaining { get; private set; }
    public bool HumanOnDefense => Drive.HumanOnDefense;
    public bool ShowStatistics => (Clock.Suspension & ClockSuspension.Statistics) != 0;
    public int SummaryOffset { get; private set; }
    public double PresentationSeconds => _presentation;
    internal float HandoffHighlight { get; private set; }
    public bool IsHalftime => !Clock.IsOvertime && Clock.Phase == ClockPhase.PeriodBreak
        && Clock.Quarter == Clock.HalftimePeriod;
    public bool IsQuarterBreak => !Clock.IsOvertime && Clock.Phase == ClockPhase.PeriodBreak;
    public bool IsRegulationEnd => Clock.IsOvertime && Clock.Phase == ClockPhase.PeriodBreak
        && Timed.OvertimePair == 1 && Timed.OvertimeAttempt == 1;
    public int UserTimeouts => Clock.Timeouts(Match.User.Definition.Id);
    public string? TimeoutNotice => Clock.TimeoutTeamId is { } team && Clock.StopReason == ClockStopReason.Timeout
        ? team == Match.User.Definition.Id ? "YOUR TIMEOUT" : $"{Match.Opponent.Definition.Name.ToUpperInvariant()} TIMEOUT"
        : null;
    public float? DelayPenaltyYards { get; private set; }
    public string Status => Timed.Finished ? $"FINAL: {Match.Team(Timed.WinnerId!).Definition.Name} wins"
        : IsRegulationEnd ? "END OF REGULATION"
        : Clock.IsOvertime ? $"OT {Timed.OvertimePair} | attempt {Timed.OvertimeAttempt}/2"
        : IsQuarterBreak ? IsHalftime ? "HALFTIME" : $"END OF Q{Clock.Quarter - 1}"
        : TimeoutNotice ?? "";

    public FullMatchSession(IGameInput input, int seed, TimedMatch match, Defense.DefensiveEngineMode engine = Defense.DefensiveEngineMode.Production,
        PlaybookFavorites? favorites = null)
    {
        _input = input; _random = new(seed ^ 0x42319); Drive = new(input, seed, match: match, engine: engine);
        Browser = new(Drive.Plays, favorites) { SpecialAvailable = CanSelectAction }; Prepare();
    }

    public StrategyContext Context()
        => new(Clock.RegulationPeriods == 2 ? Clock.Quarter * 2 : Clock.Quarter, Clock.RemainingSeconds, Clock.IsOvertime, Match.Offense.Score - Match.Defense.Score,
            Match.Series.Down, Match.Series.OwnYardLine, Match.Series.Distance, Clock.Timeouts(Match.Defense.Definition.Id),
            Clock.PlaySeconds, Clock.StopReason == ClockStopReason.Running);

    private void Prepare()
    {
        Browser.Close();
        DefensiveBrowserCursor = null;
        SelectedKickDefense = null;
        _presentation = _actionSeconds = 0; Kick = null; SpecialTeams = null; DelayPenaltyYards = null;
        HandoffHighlight = 0;
        if (Timed.KickoffReceiverId != null && Clock.Phase == ClockPhase.PreSnap)
        {
            Timed.PrepareKickoff(); Drive.PrepareSpecialTeams(); Action = MatchAction.Kickoff;
            SpecialTeams = new(true, 35, _random); SnapRemaining = 6;
            if (_input.OpenPlaybookAtPreSnap && UserDefendingKick) OpenDefensiveBrowser();
            return;
        }
        Action = HumanOnDefense ? MatchStrategy.Choose(Context()) : MatchAction.Scrimmage;
        SnapRemaining = Math.Max(6, MatchStrategy.Cadence(Context(), 6 + _random.NextDouble() * 2));
        if (Action == MatchAction.FieldGoal) Kick = new(Drive.Plays.LineOfScrimmage);
        if (Action == MatchAction.Punt) SpecialTeams = new(false, Match.Series.OwnYardLine, _random);
        if (_input.OpenPlaybookAtPreSnap && UserDefendingKick && Clock.Phase == ClockPhase.PreSnap)
            OpenDefensiveBrowser();
        if (_input.OpenPlaybookAtPreSnap && Action == MatchAction.Scrimmage && Clock.Phase == ClockPhase.PreSnap)
        {
            if (HumanOnDefense) OpenDefensiveBrowser();
            else
            {
                Browser.Team = Match.Offense.OffensiveAttributes;
                Browser.Open();
            }
        }
    }

    private bool CanSelectAction(MatchAction action)
    {
        if (DelayPenaltyYards != null || Action == MatchAction.Kickoff || HumanOnDefense || Drive.Live || Drive.LastResult != null || Clock.Phase != ClockPhase.PreSnap) return false;
        if (action == MatchAction.Punt && (Clock.IsOvertime || Match.Series.Down != 4)) return false;
        if (action == MatchAction.FieldGoal && FieldGoalAttempt.DistanceFrom(Drive.Plays.LineOfScrimmage) > FieldGoalAttempt.MaxDistance) return false;
        return action != MatchAction.Kickoff;
    }

    public bool SelectAction(MatchAction action)
    {
        if (!CanSelectAction(action)) return false;
        Action = action; Kick = action == MatchAction.FieldGoal ? new(Drive.Plays.LineOfScrimmage) : null;
        SpecialTeams = action == MatchAction.Punt ? new(false, Match.Series.OwnYardLine, _random) : null;
        return true;
    }

    public void Restart()
    {
        Browser.Close();
        Replay.Unload(); Drive.Restart(); SummaryOffset = 0; Prepare();
    }

    public void Update(float dt, MatchInput? input = null)
    {
        if (!float.IsFinite(dt) || dt < 0) throw new ArgumentOutOfRangeException(nameof(dt));
        input ??= new();
        if (input.Restart) { Restart(); return; }
        bool canBrowse = DelayPenaltyYards == null && !Drive.Live && Drive.LastResult == null && (Action == MatchAction.Scrimmage || UserDefendingKick)
            && Clock.Phase == ClockPhase.PreSnap;
        bool browsing = canBrowse && (Browser.IsOpen || DefensiveBrowserCursor.HasValue || input.Browser?.Toggle == true);
        if (browsing) input = input with { Call = null, Run = null, Ready = false, Kick = false, Punt = false,
            Kneel = false, Flip = false, Replay = false, Statistics = false, SummaryScroll = 0,
            Pause = input.Browser?.Close == true ? false : input.Pause };
        if (input.Statistics)
        {
            if (ShowStatistics) Clock.Resume(ClockSuspension.Statistics); else Clock.Suspend(ClockSuspension.Statistics);
        }
        SummaryOffset = Math.Clamp(SummaryOffset + input.SummaryScroll, 0, Math.Max(0, Match.History.Count - 5));
        if (input.Focused) Clock.Resume(ClockSuspension.FocusLoss); else Clock.Suspend(ClockSuspension.FocusLoss);
        if (input.Pause)
        {
            if ((Clock.Suspension & ClockSuspension.Pause) != 0) Clock.Resume(ClockSuspension.Pause);
            else Clock.Suspend(ClockSuspension.Pause);
        }
        bool canReplay = !Drive.Live && !ShowStatistics && (Clock.Suspension & ~ClockSuspension.Replay) == 0;
        if (input.Replay && canReplay && (Replay.IsPlaying || Drive.LastReplay != null))
        {
            if (Replay.IsPlaying) { Replay.Unload(); Clock.Resume(ClockSuspension.Replay); }
            else if (Drive.LastReplay is { } clip) { Replay.Load(clip, ReplayPlaybackPolicy.GetSpeed(clip)); Clock.Suspend(ClockSuspension.Replay); }
            return; // Replay edges cannot also acknowledge a result or snap the next play.
        }
        if (Replay.IsPlaying)
        {
            if ((Clock.Suspension & ~ClockSuspension.Replay) == 0)
            {
                Replay.Update(dt);
                if (Replay.IsComplete || input.Ready) { Replay.Unload(); Clock.Resume(ClockSuspension.Replay); }
            }
            return;
        }
        if (Clock.Suspension != ClockSuspension.None || Timed.Finished) return;
        HandoffHighlight = Math.Max(0, HandoffHighlight - dt / .65f);
        if (DelayPenaltyYards != null)
        {
            // Acknowledging the penalty cannot also snap; the reset play clock starts next update.
            if (input.Ready) DelayPenaltyYards = null;
            return;
        }
        if (input.Timeout && Action != MatchAction.Kickoff && Clock.TryTimeout(Match.User.Definition.Id))
        {
            if (HumanOnDefense) SnapRemaining = Math.Max(6, SnapRemaining);
            return;
        }
        if (browsing)
        {
            if (HumanOnDefense || UserDefendingKick)
            {
                // Give the player time to compare calls before starting the opponent's cadence.
                BrowseDefense(input.Browser ?? new());
                return;
            }
            if (MatchStrategy.DefensiveTimeout(Context())) Clock.TryTimeout(Match.Opponent.Definition.Id);
            Browser.Team = Match.Offense.OffensiveAttributes;
            string? id = Browser.Update(input.Browser ?? new(), out var action);
            if (action.HasValue) { SelectAction(action.Value); return; }
            if (id != null) Drive.SelectOffenseById(id, Browser.Preview!.IsFlipped);
            float previewLos = Drive.Plays.LineOfScrimmage;
            int previewQuarter = Clock.Quarter;
            AdvancePreSnap(dt); // Browsing consumes the normal play clock.
            if (Drive.Plays.LineOfScrimmage != previewLos) Browser.RebasePreview();
            if (Drive.Live || HumanOnDefense || Clock.Quarter != previewQuarter || Clock.Phase != ClockPhase.PreSnap)
                Browser.Close();
            return;
        }
        if (!HumanOnDefense && MatchStrategy.DefensiveTimeout(Context())) Clock.TryTimeout(Match.Opponent.Definition.Id);
        if (Drive.Live && SpecialTeams is { } special)
        {
            if (!special.IsKickoff || special.Phase == SpecialTeamsPhase.Return) Timed.Advance(dt);
            if (!UserReceivingKick && input.SwitchDefender) special.SwitchCoveragePlayer();
            var movement = Constants.OrientDirection(_input.GetMovementDirection(),
                Drive.Execution.ScreenRelativeDefensiveInput && UserReceivingKick);
            special.Update(dt, movement, _input.IsSprintHeld(), UserReceivingKick, input.BlockJump);
            if (special.Result is { } result)
                Drive.ResolveSpecial(special.IsKickoff ? PlayEndReason.Kickoff : PlayEndReason.Punt,
                    Math.Clamp(100 - result.ReceivingYard, 0, 100), result);
            return;
        }
        if (Drive.Live)
        {
            if (Action == MatchAction.Scrimmage)
            {
                if (input.SwitchDefender) Drive.SwitchDefender();
                Drive.Update(dt);
                return;
            }
            Timed.Advance(dt); _actionSeconds += dt;
            if (Action == MatchAction.FieldGoal && HumanOnDefense && Kick!.BlockRush != null)
            {
                if (Kick.Phase == KickPhase.Snap) Kick.UpdateBlockRush(dt, input.BlockJump, _cpuKickGood);
                else Kick.Update(dt);
                if (Kick.Phase == KickPhase.Result)
                    Drive.ResolveSpecial(Kick.IsBlocked ? PlayEndReason.FieldGoalBlocked
                        : Kick.IsGood ? PlayEndReason.FieldGoalGood : PlayEndReason.FieldGoalMissed,
                        Math.Max(1, Match.ActivePlay!.Series.OwnYardLine - 7));
                return;
            }
            if (Action == MatchAction.FieldGoal && HumanOnDefense) Kick!.Update(dt);
            if (Action == MatchAction.FieldGoal && !HumanOnDefense)
            {
                if (input.Ready) Kick!.PressSpace();
                Kick!.Update(dt);
                if (Kick.Phase != KickPhase.Result) return;
                Drive.ResolveSpecial(Kick.IsGood ? PlayEndReason.FieldGoalGood : PlayEndReason.FieldGoalMissed,
                    Match.ActivePlay!.Series.OwnYardLine - 7);
            }
            else if (_actionSeconds >= (Action == MatchAction.FieldGoal ? 2.05 : .75))
            {
                var play = Match.ActivePlay!;
                Drive.ResolveSpecial(Action switch { MatchAction.Kneel => PlayEndReason.Kneel,
                    MatchAction.Punt => PlayEndReason.Punt, _ => _cpuKickGood ? PlayEndReason.FieldGoalGood : PlayEndReason.FieldGoalMissed },
                    play.Series.OwnYardLine - (Action == MatchAction.Kneel ? 1 : Action == MatchAction.FieldGoal ? 7 : 0));
            }
            return;
        }
        if (Drive.LastResult != null || Clock.Phase == ClockPhase.PeriodBreak)
        {
            int resultPeriod = Clock.Quarter;
            Timed.Advance(dt);
            if (Timed.Finished) return;
            if (Clock.Quarter != resultPeriod) return; // Show a newly reached break before accepting Space.
            _presentation += dt;
            // A change of possession or a period break gives the player time to read the result.
            bool summary = Drive.LastResult?.DriveEnded == true || Clock.Phase == ClockPhase.PeriodBreak;
            if ((summary ? input.Ready : _presentation >= 1.25) && Drive.Continue())
            {
                Prepare();
                if (summary) HandoffHighlight = 1;
            }
            return;
        }
        if (Action == MatchAction.Kickoff && SpecialTeams != null)
        {
            SnapRemaining -= dt;
            if (input.Ready || UserReceivingKick && SnapRemaining <= 0)
            {
                if (Timed.Advance(0, "special.kickoff") != null) SpecialTeams.Start();
            }
            return;
        }
        if (HumanOnDefense)
        {
            if (input.Call is >= 0 and < 10) Drive.SelectDefense(Drive.Calls[input.Call.Value].Id);
            if (Action == MatchAction.Scrimmage)
            {
                if (input.Flip) Drive.FlipPressure();
                if (input.DefensiveVariantStep != 0) Drive.CyclePressure(input.DefensiveVariantStep);
                if (input.DefensivePersonnel) Drive.CyclePersonnel();
                if (input.DefensiveFront) Drive.CycleFront();
                if (input.SwitchDefender) Drive.SwitchDefender();
            }
            if (input.Ready) SnapRemaining = 0;
        }
        else
        {
            if (input.Call is { } pass && Drive.SelectOffense(pass)) SelectAction(MatchAction.Scrimmage);
            if (input.Run is { } run && Drive.SelectOffense(run, true)) SelectAction(MatchAction.Scrimmage);
            if (input.Flip) Drive.SelectOffense(0, flip: true);
            if (input.Kick) SelectAction(MatchAction.FieldGoal);
            if (input.Punt) SelectAction(MatchAction.Punt);
            if (input.Kneel) SelectAction(MatchAction.Kneel);
        }
        int quarter = Clock.Quarter;
        double playSeconds = Clock.PlaySeconds;
        AdvancePreSnap(dt);
        if (DelayPenaltyYards != null) return;
        if (Clock.Quarter != quarter || Clock.Phase != ClockPhase.PreSnap || Clock.PlaySeconds > playSeconds) return;
        if (HumanOnDefense)
        {
            // A timeout can invalidate a previously safe kneel plan.
            var previousAction = Action;
            Action = MatchStrategy.Choose(Context());
            if (Action == MatchAction.Punt && SpecialTeams == null) SpecialTeams = new(false, Match.Series.OwnYardLine, _random);
            if (Action != MatchAction.Punt) SpecialTeams = null;
            if (Action == MatchAction.FieldGoal) Kick ??= new(Drive.Plays.LineOfScrimmage);
            else Kick = null;
            if (Action != previousAction)
            {
                SelectedKickDefense = null;
                if (_input.OpenPlaybookAtPreSnap && UserDefendingKick)
                {
                    OpenDefensiveBrowser();
                    return;
                }
            }
            SnapRemaining -= dt;
        }
        if (!(HumanOnDefense ? SnapRemaining <= 0 : input.Ready)) return;
        if (Action == MatchAction.Scrimmage) { Drive.Snap(); return; }
        if (Timed.Advance(0, $"special.{Action.ToString().ToLowerInvariant()}") == null) return;
        _actionSeconds = 0;
        if (Action == MatchAction.Punt) SpecialTeams!.Start();
        if (Action == MatchAction.FieldGoal)
        {
            Kick = new(Drive.Plays.LineOfScrimmage);
            if (HumanOnDefense)
            {
                _cpuKickGood = _random.NextDouble() < MatchStrategy.KickProbability(Kick.Distance);
                if (SelectedKickDefense == KickDefenseCall.FieldGoalBlock) Kick.StartBlockRush();
                else Kick.BeginCpuFlight(_cpuKickGood);
            }
            else Kick.PressSpace();
        }
    }

    private void OpenDefensiveBrowser()
    {
        DefensiveBrowserCursor = UserDefendingKick ? 0 : DefensiveBrowserOrder.First();
    }

    private void BrowseDefense(BrowserInput input)
    {
        if (input.Close || input.Toggle && DefensiveBrowserCursor.HasValue)
        {
            DefensiveBrowserCursor = null;
            return;
        }
        if (!DefensiveBrowserCursor.HasValue)
        {
            if (input.Toggle) OpenDefensiveBrowser();
            return;
        }
        var order = UserDefendingKick ? Enumerable.Range(0, KickDefenseCalls.Count).ToList() : DefensiveBrowserOrder.ToList();
        int last = order.Count - 1;
        int cursor = Math.Clamp(input.Jump < 0 ? 0 : input.Jump > 0 ? last
            : order.IndexOf(DefensiveBrowserCursor.Value) + input.Move + input.Row * PlaybookBrowser.Columns, 0, last);
        DefensiveBrowserCursor = order[input.Suggestion ? 0 : cursor];
        if (!input.Select) return;
        int selection = DefensiveBrowserCursor.Value;
        if (UserDefendingKick)
        {
            SelectedKickDefense = KickDefenseCalls[selection];
            SpecialTeams?.SelectDefense(SelectedKickDefense.Value);
            DefensiveBrowserCursor = null;
        }
        else if (selection >= Drive.Calls.Count ? Drive.SelectSituationalDefense(selection == Drive.Calls.Count + 1)
            : Drive.SelectDefense(Drive.Calls[selection].Id))
            DefensiveBrowserCursor = null;
    }

    private void AdvancePreSnap(float dt)
    {
        var before = Match.Series;
        Drive.AdvancePreSnap(dt);
        if (Clock.StopReason == ClockStopReason.DelayOfGame && before != Match.Series)
        {
            DelayPenaltyYards = before.OwnYardLine - Match.Series.OwnYardLine;
            if (Action == MatchAction.FieldGoal)
            {
                Kick = new(Drive.Plays.LineOfScrimmage);
                if (!Kick.InRange)
                {
                    Action = MatchAction.Scrimmage;
                    Kick = null;
                }
            }
        }
    }
}
