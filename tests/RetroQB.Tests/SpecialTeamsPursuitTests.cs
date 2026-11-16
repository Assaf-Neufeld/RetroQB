using System.Numerics;
using RetroQB.AI;
using RetroQB.Core;
using RetroQB.Data;
using RetroQB.Development;
using RetroQB.Gameplay;
using RetroQB.Rendering;

namespace RetroQB.Tests;

public sealed class SpecialTeamsPursuitTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void OnlyKickingTeamCanSwitchCoverageDuringFlightAndReturn(bool kickoff, bool receiving)
    {
        var user = TeamCatalog.Get("ballers");
        var cpu = TeamCatalog.ForStage(SeasonStage.RegularSeason);
        bool userStartsWithBall = kickoff ? receiving : !receiving;
        string openingTeam = (userStartsWithBall ? user : cpu).Id;
        var input = new ScriptedInput();
        var session = new FullMatchSession(input, 101, new(user, cpu, openingTeam,
            start: new(20, 4, 8), specialTeams: kickoff));
        if (!kickoff && !receiving) Assert.True(session.SelectAction(MatchAction.Punt));
        var play = Assert.IsType<SpecialTeamsPlay>(session.SpecialTeams);
        var original = play.ControlledCoveragePlayer;
        Assert.Equal(receiving, session.UserReceivingKick);
        session.Update(0, new(Ready: true, SwitchDefender: true));
        Assert.Equal(SpecialTeamsPhase.Snap, play.Phase);
        session.Update(.4f, new(SwitchDefender: true));
        Assert.Same(original, play.ControlledCoveragePlayer);
        session.Update(.4f);
        Assert.Equal(SpecialTeamsPhase.Flight, play.Phase);
        Assert.Equal(!receiving, FullMatchRenderer.SidebarControls(session, session.HumanOnDefense).Contains("Right Shift: switch defender"));
        play.Kicker.Position = play.BallPosition;
        session.Update(0, new(SwitchDefender: true));
        Assert.Same(receiving ? original : play.Kicker, play.ControlledCoveragePlayer);

        for (int i = 0; play.Phase == SpecialTeamsPhase.Flight && i < 400; i++)
            session.Update(1f / 120);
        Assert.Equal(SpecialTeamsPhase.Return, play.Phase);
        for (int i = 0; i < play.Coverage.Count; i++) play.Coverage[i].Position = new(3 + 4 * i, 10);
        for (int i = 0; i < play.Blockers.Count; i++) play.Blockers[i].Position = new(3 + 4 * i, 115);
        play.Kicker.Position = new(47, 10);
        var next = play.Coverage[0];
        next.Position = play.Returner.Position - new Vector2(0, 5);
        input.Frame = new(Movement: Vector2.UnitX);
        session.Update(1f / 120, new(SwitchDefender: true));
        Assert.Same(receiving ? original : next, play.ControlledCoveragePlayer);
        if (!receiving)
        {
            Assert.Equal(new Vector2(7.1f, 0), next.Velocity);
            Assert.True(play.Kicker.Velocity.Y > 0);
        }
    }

    private sealed class ReturnableKickRandom : Random
    {
        public override int Next(int maxValue) => 1;
        public override double NextDouble() => .5;
    }

    private static SpecialTeamsPlay StartReturn(bool kickoff, KickDefenseCall? call = null)
    {
        var play = new SpecialTeamsPlay(kickoff, 35, new ReturnableKickRandom());
        if (call.HasValue) play.SelectDefense(call.Value);
        play.Start();
        for (int tick = 0; play.Phase is SpecialTeamsPhase.Snap or SpecialTeamsPhase.Flight && tick < 600; tick++)
            play.Update(1f / 120, Vector2.Zero, false, true);
        Assert.Equal(SpecialTeamsPhase.Return, play.Phase);
        return play;
    }

    [Theory]
    [InlineData(true, KickDefenseCall.ReturnLeft, -1)]
    [InlineData(true, KickDefenseCall.ReturnRight, 1)]
    [InlineData(false, KickDefenseCall.ReturnLeft, -1)]
    [InlineData(false, KickDefenseCall.ReturnRight, 1)]
    public void LaneBlockerSealsAPursuerAwayFromTheReturn(bool kickoff, KickDefenseCall call, int side)
    {
        var play = StartReturn(kickoff, call);
        for (int i = 0; i < play.Coverage.Count; i++) play.Coverage[i].Position = new(3 + i * 4, 12);
        play.Kicker.Position = new(26, 12);
        for (int i = 0; i < play.Blockers.Count; i++) play.Blockers[i].Position = new(3 + i * 4, 115);
        play.Returner.Position = new(play.ReturnLaneX, 75);
        var threat = play.Coverage[0];
        threat.Position = new(play.ReturnLaneX, 69);
        play.Blockers[0].Position = threat.Position + new Vector2(side * 1.5f, 1);
        play.Update(.24f, -Vector2.UnitY, false, true);
        Assert.Contains(threat, play.ActiveReturnBlocks);
        Assert.True((threat.Position.X - play.ReturnLaneX) * side < -.15f);
        Assert.Equal(SpecialTeamsPhase.Return, play.Phase);
    }

    [Theory]
    [InlineData(false, 30)] [InlineData(false, 60)] [InlineData(false, 120)]
    [InlineData(true, 30)] [InlineData(true, 60)] [InlineData(true, 120)]
    public void EveryCoveragePlayerCanLeaveHisLaneToInterceptAReturn(bool kickoff, int hz)
    {
        // Repeat for every lane and the kicker, including players who were not
        // among the two closest defenders when the kick was caught.
        for (int index = 0; index < 11; index++)
        {
            var play = StartReturn(kickoff);
            var coverage = play.Coverage.Append(play.Kicker).ToArray();
            play.Returner.Position = new(26, 65);
            for (int i = 0; i < coverage.Length; i++) coverage[i].Position = new(3 + i * 4, 1);
            for (int i = 0; i < play.Blockers.Count; i++) play.Blockers[i].Position = new(3 + i * 4, 115);
            coverage[index].Position = new(12, 50);

            for (int tick = 0; play.Phase == SpecialTeamsPhase.Return && tick < hz * 6; tick++)
                play.Update(1f / hz, -Vector2.UnitY, false, true);

            Assert.Equal(SpecialTeamsPhase.Result, play.Phase);
            Assert.False(play.Result!.Touchdown);
            Assert.True(Vector2.Distance(coverage[index].Position, play.Returner.Position) < 1.5f,
                $"Coverage player {index} must close for contact rather than escort the returner in his lane.");
        }
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void CoverageRecomputesItsInterceptWhenTheReturnerCuts(bool kickoff)
    {
        var play = StartReturn(kickoff);
        var coverage = play.Coverage.Append(play.Kicker).ToArray();
        play.Returner.Position = new(26, 65);
        for (int i = 0; i < coverage.Length; i++) coverage[i].Position = new(3 + i * 4, 1);
        for (int i = 0; i < play.Blockers.Count; i++) play.Blockers[i].Position = new(3 + i * 4, 115);
        var defender = coverage[0];
        defender.Position = new(26, 50);

        play.Update(1f / 120, Vector2.UnitX, true, true);
        Assert.True(defender.Velocity.X > .5f);
        play.Update(1f / 120, -Vector2.UnitX, true, true);
        Assert.True(defender.Velocity.X < -.5f);
        Assert.True(defender.Velocity.Length() <= 7.1f + .001f);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void ControlledCoveragePlayerRemainsManualDuringReturn(bool kickoff)
    {
        var play = StartReturn(kickoff);
        var controlled = play.ControlledCoveragePlayer;
        controlled.Position = new(12, 50);
        var start = controlled.Position;
        play.Update(1f / 120, Vector2.Zero, false, false);
        Assert.Equal(start, controlled.Position);
        Assert.Equal(Vector2.Zero, controlled.Velocity);
    }
}
