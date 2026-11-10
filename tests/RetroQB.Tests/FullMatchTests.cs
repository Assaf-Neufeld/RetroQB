using RetroQB.AI;
using RetroQB.Development;
using RetroQB.Gameplay;
using RetroQB.Data;
using RetroQB.Core;

namespace RetroQB.Tests;

public sealed class FullMatchTests
{
    [Fact]
    public void IncompleteBeyondBackBoundaryReturnsToLineOfScrimmage()
    {
        var s = New(); var p = s.Timed.Advance(0, "fixture")!;
        var contact = new RetroQB.Gameplay.Controllers.PlayContact(PlayEndReason.Incomplete, new(25, 122));
        var result = s.Timed.Resolve(contact.ToEvent(p, new(PassAttempt: true)));
        Assert.Equal(20, result.NextSeries!.OwnYardLine); Assert.Equal(0, result.Gain);
    }
    private static FullMatchSession New(DriveStart? start = null, bool cpu = false, double seconds = 180)
    {
        var u = TeamCatalog.Get("ballers"); var o = TeamCatalog.ForStage(SeasonStage.RegularSeason);
        return new(new ScriptedInput(), 101, new(u, o, cpu ? o.Id : u.Id, start: start, quarterSeconds: seconds));
    }
    private static void End(FullMatchSession s, PlayEndReason reason, float spot)
    {
        Assert.NotNull(s.Timed.Advance(0, "fixture"));
        s.Drive.ResolveSpecial(reason, spot);
    }
    private static void Continue(FullMatchSession s) => s.Update(1.3f, new(Ready: true));

    [Theory]
    [InlineData(20, 5, false)]
    [InlineData(6, 3, false)]
    [InlineData(20, 5, true)]
    public void DelayPenaltyWaitsForAcknowledgementWithoutConsumingClocksOrSnapping(float spot, float loss, bool browsing)
    {
        var s = New(new(spot, 3, 10));
        if (browsing) s.Update(0, new(Browser: new(Toggle: true)));
        s.Update(20, new(Ready: true));
        Assert.Equal(loss, s.DelayPenaltyYards);
        Assert.Equal(browsing, s.Browser.IsOpen);
        Assert.Equal(new DriveStart(spot - loss, 3, 10 + loss), s.Match.Series);
        Assert.Equal(20, s.Clock.PlaySeconds);
        Assert.False(s.Drive.Live);

        var clock = s.Clock.Snapshot();
        s.Update(60, new(Timeout: true, Kick: true, Call: 1));
        Assert.Equal(clock, s.Clock.Snapshot());
        Assert.Equal(loss, s.DelayPenaltyYards);
        Assert.Empty(s.Match.History);
        Assert.False(s.SelectAction(MatchAction.Kneel));

        s.Update(10, new(Ready: true));
        Assert.Null(s.DelayPenaltyYards);
        Assert.Equal(clock, s.Clock.Snapshot());
        Assert.False(s.Drive.Live);
        if (browsing) s.Update(0, new(Browser: new(Close: true)));
        s.Update(0, new(Ready: true));
        Assert.True(s.Drive.Live);
        Assert.Equal(spot - loss, s.Match.ActivePlay!.Series.OwnYardLine);
    }

    [Fact]
    public void DelayPenaltyCancelsFieldGoalThatMovesOutOfRange()
    {
        var s = New(new(40));
        s.Update(0, new(Kick: true));
        Assert.Equal(77f, s.Kick!.Distance);

        s.Update(20);
        Assert.Equal(5f, s.DelayPenaltyYards);
        Assert.Equal(MatchAction.Scrimmage, s.Action);
        Assert.Null(s.Kick);

        s.Update(0, new(Ready: true));
        Assert.False(s.Drive.Live);
        s.Update(0, new(Ready: true));
        Assert.Equal(s.Drive.Plays.SelectedPlay.Id, s.Match.ActivePlay!.CallId);
        Assert.Equal(35f, s.Match.ActivePlay.Series.OwnYardLine);
    }

    [Fact]
    public void DelayPenaltyKeepsFieldGoalAtMaximumRange()
    {
        var s = New(new(42));
        s.Update(0, new(Kick: true));
        Assert.Equal(75f, s.Kick!.Distance);

        s.Update(20);
        Assert.Equal(5f, s.DelayPenaltyYards);
        Assert.Equal(MatchAction.FieldGoal, s.Action);
        Assert.Equal(FieldGoalAttempt.MaxDistance, s.Kick!.Distance);

        s.Update(0, new(Ready: true));
        Assert.False(s.Drive.Live);
        s.Update(0, new(Ready: true));
        Assert.True(s.Drive.Live);
        Assert.Equal(KickPhase.Snap, s.Kick.Phase);
    }

    [Fact]
    public void RestartClearsPendingPenaltyWindow()
    {
        var s = New();
        s.Update(20);
        Assert.NotNull(s.DelayPenaltyYards);
        s.Restart();
        Assert.Null(s.DelayPenaltyYards);
        Assert.Equal(new DriveStart(), s.Match.Series);
    }

    [Theory]
    [InlineData(PlayEndReason.Tackle)]
    [InlineData(PlayEndReason.Touchdown)]
    public void HalftimeOnRunningResultShowsBeforeSameFrameReadyCanContinue(PlayEndReason reason)
    {
        var u = TeamCatalog.Get("ballers"); var o = TeamCatalog.ForStage(SeasonStage.RegularSeason);
        var s = new FullMatchSession(new ScriptedInput(), 101, new(u, o, u.Id,
            quarterSeconds: .5, regulationPeriods: 2, specialTeams: false));
        if (reason == PlayEndReason.Touchdown)
        {
            Assert.NotNull(s.Timed.Advance(0, "fixture"));
            s.Timed.Advance(.5);
            s.Drive.ResolveSpecial(reason, 100);
        }
        else
        {
            End(s, reason, 21);
            s.Update(.75f, new(Ready: true));
        }
        Assert.True(s.IsHalftime);
        Assert.Equal(o.Id, s.Match.PossessionId);
        var clock = s.Clock.Snapshot();
        s.Update(10);
        Assert.True(s.IsHalftime);
        Assert.Equal(clock, s.Clock.Snapshot());
        s.Update(0, new(Ready: true));
        Assert.False(s.IsHalftime);
        Assert.Equal(ClockPhase.PreSnap, s.Clock.Phase);
    }

    [Theory]
    [InlineData(PlayEndReason.Tackle, false, false)]
    [InlineData(PlayEndReason.Tackle, false, true)]
    [InlineData(PlayEndReason.Sack, false, false)]
    [InlineData(PlayEndReason.Sack, false, true)]
    [InlineData(PlayEndReason.Incomplete, true, false)]
    [InlineData(PlayEndReason.Incomplete, true, true)]
    [InlineData(PlayEndReason.PassDefended, true, false)]
    [InlineData(PlayEndReason.PassDefended, true, true)]
    [InlineData(PlayEndReason.OutOfBounds, true, false)]
    [InlineData(PlayEndReason.OutOfBounds, true, true)]
    public void PlayEndingControlsClockDuringResultAndNextPreparation(PlayEndReason reason, bool stops, bool cpu)
    {
        var s = New(cpu: cpu);
        End(s, reason, 21);
        double before = s.Clock.RemainingSeconds;
        double playSeconds = s.Clock.PlaySeconds;
        s.Update(.5f);
        Assert.Equal(ClockPhase.Result, s.Clock.Phase);
        Assert.Equal(stops ? before : before - .5, s.Clock.RemainingSeconds);
        Assert.Equal(playSeconds, s.Clock.PlaySeconds);
        s.Update(.75f);
        Assert.Equal(ClockPhase.PreSnap, s.Clock.Phase);
        Assert.Equal(stops ? before : before - 1.25, s.Clock.RemainingSeconds);
        s.Update(.25f);
        Assert.Equal(stops ? before : before - 1.5, s.Clock.RemainingSeconds);

        // A later inbounds play restarts time even after an incompletion or sideline stop.
        End(s, PlayEndReason.Tackle, 22);
        before = s.Clock.RemainingSeconds;
        s.Update(.5f);
        Assert.Equal(before - .5, s.Clock.RemainingSeconds);
    }

    [Fact]
    public void RunningResultCanExpirePeriodWithoutSkippingBreakOrResolvingTwice()
    {
        var s = New(seconds: .5);
        End(s, PlayEndReason.Tackle, 21);
        s.Update(.75f);
        Assert.Equal(2, s.Clock.Quarter);
        Assert.Equal(ClockPhase.PeriodBreak, s.Clock.Phase);
        Assert.Single(s.Match.History);
        Assert.Equal(.5, s.Clock.RemainingSeconds);
        s.Update(10);
        Assert.Equal(ClockPhase.PeriodBreak, s.Clock.Phase);
        Assert.Equal(.5, s.Clock.RemainingSeconds);
        Continue(s);
        Assert.Equal(ClockPhase.PreSnap, s.Clock.Phase);
        Assert.Equal(ClockStopReason.UntilSnap, s.Clock.StopReason);
    }

    [Fact]
    public void RunningResultCanFinishRegulationWhilePauseStillFreezesTime()
    {
        var s = New(cpu: true, seconds: .5);
        s.Match.User.Score = 7;
        s.Clock.StartPeriod(4); s.Timed.Continue();
        End(s, PlayEndReason.Tackle, 21);
        s.Update(5, new(Pause: true));
        Assert.Equal(.5, s.Clock.RemainingSeconds);
        Assert.False(s.Timed.Finished);
        s.Update(.75f, new(Pause: true));
        Assert.True(s.Timed.Finished);
        Assert.Equal(s.Match.User.Definition.Id, s.Timed.WinnerId);
        Assert.Single(s.Match.History);
    }

    [Fact]
    public void MATCH01_TouchdownStopAndPossessionChangesKeepTeamIdentity()
    {
        var s = New(new(99, 1, 1));
        Assert.True(s.Drive.Snap());
        s.Drive.Actors.Qb.Position = new(25, 111);
        s.Drive.Update(.01f);
        Assert.Equal(7, s.Match.User.Score); Assert.Equal(0, s.Match.Opponent.Score);
        Assert.False(s.HumanOnDefense); Continue(s);
        Assert.True(s.HumanOnDefense); Assert.Equal(new DriveStart(), s.Match.Series);
        Assert.True(s.Drive.Execution.Control.HumanOnDefense);
        for (int i = 0; i < 4; i++) { End(s, PlayEndReason.Incomplete, 20); Continue(s); }
        Assert.False(s.HumanOnDefense); Assert.False(s.Drive.Execution.Control.HumanOnDefense);
        Assert.Equal(80, s.Match.Series.OwnYardLine);
        Assert.Equal(7, s.Match.User.Score); Assert.Equal(5, s.Match.History.Count);
    }

    [Theory]
    [InlineData(30)] [InlineData(59)] [InlineData(60)] [InlineData(90)]
    public void KICK02_PuntFormationFlightAndReturnDeterminePossession(float start)
    {
        var s = New(new(start, 4, 5)); Assert.True(s.SelectAction(MatchAction.Punt));
        s.Update(0, new(Ready: true));
        Assert.Equal(SpecialTeamsPhase.Snap, s.SpecialTeams!.Phase);
        for (int tick = 0; s.Drive.Live && tick < 1800; tick++) s.Update(1f / 60);
        Assert.False(s.Drive.Live); var result = s.SpecialTeams.Result!; Assert.NotNull(result);
        Continue(s);
        Assert.Equal(!result.Touchdown, s.HumanOnDefense);
        Assert.Equal(result.Touchdown ? 20 : result.ReceivingYard, s.Match.Series.OwnYardLine);
        Assert.Equal(result.Touchdown ? 7 : 0, s.Match.User.Score + s.Match.Opponent.Score);
    }

    [Fact]
    public void KICK02_PuntRejectedBeforeFourthAndInOvertime()
    {
        var s = New(); Assert.False(s.SelectAction(MatchAction.Punt));
        s.Match.StartPossession(s.Match.User.Definition.Id, new(75, 4, 5)); s.Clock.StartOvertime(true); s.Timed.Continue();
        Assert.False(s.SelectAction(MatchAction.Punt));
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void KICK01_UserMeterScoresOnlyKickerAndMissUsesKickSpot(bool good)
    {
        var s = New(new(70, 4, 5)); Assert.True(s.SelectAction(MatchAction.FieldGoal));
        s.Update(0, new(Ready: true)); s.Update(.45f);
        Assert.Equal(KickPhase.Ready, s.Kick!.Phase);
        s.Update(0, new(Ready: true));
        s.Update((good ? .5f : .9f) / .65f); s.Update(0, new(Ready: true));
        s.Update(.5f / (.55f + s.Kick.Power * .25f)); s.Update(0, new(Ready: true)); s.Update(1.6f);
        Assert.Equal(good ? 3 : 0, s.Match.User.Score); Assert.Equal(0, s.Match.Opponent.Score);
        Continue(s); Assert.Equal(good ? 20 : 37, s.Match.Series.OwnYardLine);
        Assert.Single(s.Match.History);
    }

    [Fact]
    public void KICK03_CpuKickIsSeededAndNeverNeedsMeterInput()
    {
        var a = New(new(70, 4, 5), true); var b = New(new(70, 4, 5), true);
        foreach (var s in new[] { a, b })
        {
            Assert.Equal(MatchAction.FieldGoal, s.Action);
            for (int i = 0; i < 700 && s.Drive.LastResult == null; i++) s.Update(1f / 60);
            Assert.NotNull(s.Drive.LastResult); Assert.Equal(0, s.Match.User.Score);
            Assert.True(s.Match.Opponent.Score is 0 or 3);
        }
        Assert.Equal(a.Drive.LastResult, b.Drive.LastResult);
        Assert.True(MatchStrategy.KickProbability(25) > MatchStrategy.KickProbability(55));
    }

    [Theory]
    [InlineData(PlayEndReason.Touchdown, 100)] [InlineData(PlayEndReason.Interception, 40)]
    [InlineData(PlayEndReason.FieldGoalMissed, 60)]
    public void MATCH02_FinalHalfResultResolvesOnceThenHalftimeOverridesPossession(PlayEndReason reason, float spot)
    {
        var s = New(seconds: 1); s.Clock.StartPeriod(2); s.Timed.Continue();
        var p = s.Timed.Advance(0, "fixture")!; s.Timed.Advance(2);
        var result = s.Drive.ResolveSpecial(reason, spot);
        Assert.Equal(3, s.Clock.Quarter); Assert.Equal(s.Match.SecondHalfReceiverId, s.Match.PossessionId);
        Assert.Equal(20, s.Match.Series.OwnYardLine);
        Assert.Equal(result, s.Timed.Resolve(result.Event)); Assert.Single(s.Match.History);
        Continue(s); Assert.True(s.HumanOnDefense); Assert.Equal(20, s.Match.Series.OwnYardLine);
    }

    [Theory]
    [InlineData(PlayEndReason.Touchdown, 100)] [InlineData(PlayEndReason.FieldGoalGood, 60)]
    public void MATCH03_ZeroDoesNotFinishLivePlayAndLastScoreCanWin(PlayEndReason reason, float spot)
    {
        var s = New(seconds: 1); s.Match.Opponent.Score = 2; s.Clock.StartPeriod(4); s.Timed.Continue();
        s.Timed.Advance(0, "fixture"); s.Timed.Advance(5);
        Assert.False(s.Timed.Finished); s.Drive.ResolveSpecial(reason, spot);
        Assert.True(s.Timed.Finished); Assert.Equal(s.Match.User.Definition.Id, s.Timed.WinnerId);
    }

    [Fact]
    public void MATCH03_TwentyOneDoesNotEndRegulation()
    {
        var s = New(); s.Match.User.Score = 21; End(s, PlayEndReason.Kneel, 19);
        Assert.False(s.Timed.Finished);
    }

    [Theory]
    [InlineData(20, 19, 0)] [InlineData(.5f, 20, 2)]
    public void MATCH04_KneelIsLiveConsumesDownAndYardOrSafety(float start, float expected, int defensePoints)
    {
        var s = New(new(start)); Assert.True(s.SelectAction(MatchAction.Kneel));
        s.Update(0, new(Ready: true)); Assert.True(s.Drive.Live); s.Update(.8f);
        Assert.Equal(PlayEndReason.Kneel, s.Drive.LastResult!.Event.Reason);
        Assert.Equal(defensePoints, s.Match.Opponent.Score); Continue(s);
        Assert.Equal(expected, s.Match.Series.OwnYardLine);
        if (defensePoints == 0) { Assert.Equal(2, s.Match.Series.Down); Assert.Equal(ClockStopReason.Running, s.Clock.StopReason); }
    }

    [Theory]
    [InlineData(-3, MatchAction.FieldGoal)] [InlineData(-4, MatchAction.Scrimmage)]
    public void LATE01_CpuTiesWithKickButNeedsTouchdownDownFour(int margin, MatchAction action)
        => Assert.Equal(action, MatchStrategy.Choose(new(4, 25, false, margin, 4, 70, 5, 0, 20, false)));

    [Fact]
    public void LATE02_TrailingCpuDefenseUsesOneTimeoutPerInboundsEvent()
    {
        var s = New(seconds: 30); s.Match.User.Score = 7; s.Clock.StartPeriod(4); s.Timed.Continue();
        End(s, PlayEndReason.Kneel, 19);
        for (int i = 0; i < 30; i++) s.Update(.01f);
        Assert.Equal(2, s.Clock.Timeouts(s.Match.Opponent.Definition.Id));
        Assert.Equal(ClockStopReason.Timeout, s.Clock.StopReason);
    }

    [Theory]
    [InlineData(40, 0, 1, true)] [InlineData(60, 0, 1, false)]
    [InlineData(40, 3, 1, false)] [InlineData(10, 0, 4, false)]
    public void LATE03_KneelOnlyWhenRemainingDownsAndTimeoutsGuaranteeExhaustion(double seconds, int timeouts, int down, bool safe)
        => Assert.Equal(safe, MatchStrategy.CanKneelOut(new(4, seconds, false, 7, down, 20, 10, timeouts, 20, false)));

    [Fact]
    public void OT02_TiedPairReversesOpenerThenDecisivePairFinishesOnce()
    {
        var s = new FullMatchSession(new ScriptedInput(), 101, FullMatchScenarioLauncher.Create("overtime-pairs"));
        string first = s.Match.PossessionId;
        End(s, PlayEndReason.FieldGoalGood, 68); Continue(s);
        Assert.Equal(2, s.Timed.OvertimeAttempt); Assert.NotEqual(first, s.Match.PossessionId);
        End(s, PlayEndReason.FieldGoalGood, 68); Continue(s);
        Assert.Equal(2, s.Timed.OvertimePair); Assert.NotEqual(first, s.Match.PossessionId);
        Assert.Equal(75, s.Match.Series.OwnYardLine); Assert.Equal(1, s.Clock.Timeouts(first));
        End(s, PlayEndReason.Interception, 80); Continue(s);
        Assert.False(s.Timed.Finished); Assert.Equal(first, s.Match.PossessionId);
        End(s, PlayEndReason.FieldGoalGood, 68);
        Assert.True(s.Timed.Finished); Assert.Equal(first, s.Timed.WinnerId);
        var end = s.Drive.LastResult!; s.Timed.Resolve(end.Event); Assert.Equal(6, s.Match.Team(first).Score);
    }

    [Theory]
    [InlineData("timed-short")] [InlineData("late-protect-lead")] [InlineData("overtime-pairs")]
    public void RestartClearsMatchPresentationAndPreservesOpeningReceiver(string scenario)
    {
        var s = new FullMatchSession(new ScriptedInput(), 101, FullMatchScenarioLauncher.Create(scenario));
        string opener = s.Match.OpeningReceiverId; s.Clock.TryTimeout(opener);
        s.Update(0, new(Pause: true)); s.Restart();
        Assert.Equal(opener, s.Match.PossessionId); Assert.Equal(1, s.Clock.Quarter);
        Assert.Equal(ClockSuspension.None, s.Clock.Suspension); Assert.False(s.Clock.IsOvertime);
        Assert.Equal(0, s.Match.User.Score + s.Match.Opponent.Score); Assert.Empty(s.Match.History);
        Assert.Null(s.Drive.LastReplay); Assert.Null(s.Drive.LastResult); Assert.Null(s.Kick);
        Assert.Equal(3, s.Clock.Timeouts(opener)); Assert.Equal(new DriveStart(), s.Match.Series);
    }
}
