using System.Numerics;
using RetroQB.AI;
using RetroQB.Core;
using RetroQB.Data;
using RetroQB.Gameplay;
using RetroQB.Input;
using RetroQB.Stats;

namespace RetroQB.Tests;

public sealed class NormalTimedGameTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "RetroQB-Release-" + Guid.NewGuid());
    private sealed class Input : IGameInput
    {
        public bool Enter, Space, Focused = true;
        public int? Team;
        public string Text = "";
        public BrowserInput Browser = new();
        public BrowserInput GetBrowserInput() => Browser;
        public Vector2 GetMovementDirection() => Vector2.Zero;
        public bool IsSprintHeld() => false;
        public bool IsEnterPressed() => Enter;
        public bool IsSpacePressed() => Space;
        public bool IsFocused() => Focused;
        public int? GetTeamSelection() => Team;
        public string ReadTextInput(int maxLength) { var text = Text; Text = ""; return text; }
    }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
    private (GameSession Game, Input Input, PlayerRecordStore Store) Start()
    {
        var input = new Input { Enter = true, Team = 2 };
        var records = new PlayerRecordStore(Path.Combine(_directory, "records.json"), MatchRuleset.TwoSidedTimed);
        var game = GameSession.CreateTimed(input, new Random(101), records);
        game.Update(0); Assert.NotNull(game.TimedSeason); Assert.True(game.TimedSeason.Pregame);
        input.Team = null; input.Text = "Release Player";
        game.Update(0); input.Enter = false;
        Assert.False(game.TimedSeason.Pregame); Assert.Empty(game.TimedSeason.PlayerName);
        Assert.Equal(90, game.FullMatch!.Clock.RemainingSeconds); Assert.Equal(4, game.FullMatch.Clock.RegulationPeriods);
        Assert.Equal(RetroQB.Gameplay.Defense.DefensiveEngineMode.Production, game.FullMatch.Drive.Engine);
        Assert.NotNull(game.FullMatch.Drive.CompiledPlan);
        Assert.NotNull(game.FullMatch.Drive.Execution.DefenseRuntime);
        for (int tick = 0; game.FullMatch.Drive.LastResult == null && tick < 1800; tick++) game.Update(1f / 60);
        Assert.NotNull(game.FullMatch.Drive.LastResult);
        input.Space = true; game.Update(0); input.Space = false;
        return (game, input, records);
    }

    [Fact]
    public void TimeoutWorksInTheOpenPlaybookAndRefreshesOnlyAtHalftime()
    {
        var user = TeamCatalog.Get("ballers");
        var opponent = TeamCatalog.ForStage(SeasonStage.RegularSeason);
        var session = new FullMatchSession(new InputManager(_ => false), 101,
            new(user, opponent, user.Id, quarterSeconds: TimedSeason.DefaultQuarterSeconds));

        Assert.True(session.Browser.IsOpen);
        session.Update(1, new(Timeout: true, Ready: true));
        Assert.True(session.Browser.IsOpen);
        Assert.Equal(2, session.UserTimeouts);
        Assert.Equal("YOUR TIMEOUT", session.TimeoutNotice);
        Assert.Equal(90, session.Clock.RemainingSeconds);
        Assert.False(session.Drive.Live);

        session.Update(0, new(Browser: new(Select: true)));
        session.Update(0, new(Ready: true));
        session.Timed.Advance(90);
        session.Drive.ResolveSpecial(PlayEndReason.Kneel, 19);
        Assert.Equal("END OF Q1", session.Status);
        Assert.Equal(2, session.UserTimeouts);
        session.Update(30);
        Assert.Equal(ClockPhase.PeriodBreak, session.Clock.Phase);
        session.Update(0, new(Ready: true));
        Assert.True(session.Browser.IsOpen);
        Assert.False(session.Drive.Live);
        Assert.Equal(90, session.Clock.RemainingSeconds);

        session.Update(0, new(Browser: new(Select: true)));
        session.Update(0, new(Ready: true));
        session.Timed.Advance(90);
        session.Drive.ResolveSpecial(PlayEndReason.Kneel, 18);
        Assert.True(session.IsHalftime);
        Assert.Equal(3, session.UserTimeouts);
        Assert.Equal(3, session.Clock.Timeouts(opponent.Id));
    }

    [Fact]
    public void BrowserEnterSelectsCallThroughNormalSeasonInputWithoutAcceptingOrSnapping()
    {
        var (game, input, _) = Start(); using (game)
        {
            var s = game.FullMatch!;
            input.Browser = new(Toggle: true); input.Space = true; game.Update(0);
            Assert.True(s.Browser.IsOpen); Assert.False(s.Drive.Live);
            input.Browser = new(Jump: 1); input.Space = false; game.Update(0);
            string id = s.Browser.Preview!.Id;
            input.Browser = new(Select: true); input.Enter = true; game.Update(0);
            Assert.False(s.Browser.IsOpen); Assert.Equal(id, s.Drive.Plays.SelectedPlay.Id);
            Assert.False(s.Drive.Live); Assert.Empty(game.TimedSeason!.Completed);
            input.Enter = false; input.Browser = new(); input.Space = true; game.Update(0);
            Assert.True(s.Drive.Live); Assert.Equal(1, s.Match.User.GetCallCount(id));
        }
    }

    [Fact]
    public void NormalTeamMenuStartsTimedSeasonAndTouchdownGivesCpuPossessionWithoutSyntheticPoints()
    {
        var (game, input, _) = Start(); using (game)
        {
            var s = game.FullMatch!;
            Assert.Equal(OffensiveTeamPresets.All[2].Name, s.Match.User.Definition.Name);
            Assert.Equal(MatchRuleset.TwoSidedTimed, s.Match.Ruleset); Assert.InRange(s.Clock.RemainingSeconds, 70, 90);
            input.Space = true; game.Update(0); input.Space = false;
            s.Drive.Actors.Qb.Position = new(25, 111); game.Update(.01f);
            Assert.Equal(7, s.Match.User.Score); Assert.Equal(0, s.Match.Opponent.Score);
            input.Space = true; game.Update(0); input.Space = false;
            Assert.Equal(MatchAction.Kickoff, s.Action); Assert.False(s.UserReceivingKick);
            input.Space = true; game.Update(0); input.Space = false;
            for (int tick = 0; s.Drive.LastResult == null && tick < 1800; tick++) game.Update(1f / 60);
            input.Space = true; game.Update(0); input.Space = false;
            Assert.True(s.HumanOnDefense); Assert.InRange(s.Match.Series.OwnYardLine, 1, 99);
            s.Match.User.Score = 21; game.Update(0); Assert.False(s.Timed.Finished);
        }
    }

    [Fact]
    public void NormalInputFreezesOnFocusLossAndBoundsCatchupOnReturn()
    {
        var (game, input, _) = Start(); using (game)
        {
            input.Space = true; game.Update(0); input.Space = false;
            double before = game.FullMatch!.Clock.RemainingSeconds;
            input.Focused = false; game.Update(120);
            Assert.Equal(before, game.FullMatch.Clock.RemainingSeconds);
            input.Focused = true; game.Update(120);
            Assert.InRange(before - game.FullMatch.Clock.RemainingSeconds, .099, .101);
        }
    }

    [Fact]
    public void SavedNormalSeasonReturnsToTeamSelectionWithoutDuplicateSave()
    {
        var (game, input, records) = Start(); using (game)
        {
            var s = game.FullMatch!; s.Match.Opponent.Score = 7;
            s.Clock.StartPeriod(4); s.Timed.Continue(); s.Timed.Advance(0, "fixture.final"); s.Timed.Advance(90);
            s.Drive.ResolveSpecial(PlayEndReason.Kneel, 19);
            input.Enter = true; game.Update(0);
            Assert.True(game.TimedSeason!.Complete); Assert.False(game.TimedSeason.Saved);
            Assert.Empty(records.GetLeaderboard()); input.Text = "Release Player"; game.Update(0);
            Assert.True(game.TimedSeason.Saved);
            game.Update(0); Assert.Null(game.TimedSeason); Assert.Null(game.FullMatch);
            Assert.Single(records.GetLeaderboard());
            game.Update(0); Assert.NotNull(game.TimedSeason); Assert.True(game.TimedSeason.Pregame);
            Assert.Single(records.GetLeaderboard());
        }
    }

    [Fact]
    public void CpuCoordinatorIncludesEveryVerifiedCatalogCall()
    {
        var calls = new PlayManager().Catalog.Plays;
        Assert.Equal(calls.Where(p => p.Family == PlayType.Pass).Select(p => p.Id).Order(), OffensiveCoordinator.Passes.Order());
        Assert.Equal(calls.Where(p => p.Family == PlayType.Run).Select(p => p.Id).Order(), OffensiveCoordinator.Runs.Order());
    }
}
