using RetroQB.AI;
using RetroQB.Core;
using RetroQB.Data;
using RetroQB.Development;
using RetroQB.Gameplay;
using RetroQB.Gameplay.Defense;

namespace RetroQB.Tests;

public sealed class KickDefenseTests
{
    private static FullMatchSession AgainstCpu(DriveStart start)
    {
        var user = TeamCatalog.Get("ballers");
        var opponent = TeamCatalog.ForStage(SeasonStage.RegularSeason);
        return new(new ScriptedInput(), 101, new(user, opponent, opponent.Id, start: start));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FieldGoalJumpNeedsTheTimingWindow(bool timed)
    {
        var session = AgainstCpu(new(65, 4, 8));
        session.Update(0, new(Browser: new(Toggle: true)));
        session.Update(0, new(Browser: new(Select: true)));
        Assert.Equal(KickDefenseCall.FieldGoalBlock, session.SelectedKickDefense);
        session.Update(0, new(Ready: true));
        Assert.Equal(KickPhase.Snap, session.Kick!.Phase);
        session.Update(.65f, new(BlockJump: !timed));
        session.Update(.25f, new(BlockJump: timed));
        if (!timed) session.Update(2);
        Assert.Equal(timed, session.Kick.IsBlocked);
        Assert.NotNull(session.Drive.LastResult);
        if (timed)
        {
            Assert.Equal(PlayEndReason.FieldGoalBlocked, session.Drive.LastResult.Event.Reason);
            Assert.Equal(session.Match.User.Definition.Id, session.Drive.LastResult.NextPossession!.TeamId);
            Assert.Equal(0, session.Drive.LastResult.Points);
        }
    }

    [Fact]
    public void PuntReturnCallsShiftBlockersToOppositeSides()
    {
        var left = new SpecialTeamsPlay(false, 20, new(101));
        var right = new SpecialTeamsPlay(false, 20, new(101));
        left.SelectDefense(KickDefenseCall.ReturnLeft);
        right.SelectDefense(KickDefenseCall.ReturnRight);
        left.Start();
        right.Start();
        left.Update(1.1f, default, false, true);
        right.Update(1.1f, default, false, true);
        Assert.True(left.Blockers.Average(b => b.Position.X) < right.Blockers.Average(b => b.Position.X));
    }

    [Fact]
    public void PuntBlockRecoversAtTheKickSpot()
    {
        var session = AgainstCpu(new(20, 4, 8));
        Assert.Equal(MatchAction.Punt, session.Action);
        session.Update(0, new(Browser: new(Toggle: true)));
        session.Update(0, new(Browser: new(Jump: 1, Select: true)));
        session.Update(0, new(Ready: true));
        session.Update(.75f);
        session.Update(.25f, new(BlockJump: true, SwitchDefender: true));
        var result = session.Drive.LastResult!;
        Assert.True(result.Event.KickReturn!.Blocked);
        Assert.Equal(session.Match.User.Definition.Id, result.NextPossession!.TeamId);
        Assert.Equal(94, result.NextPossession.Series.OwnYardLine);
    }

    [Theory]
    [InlineData(false, DefensePackage.Dime, DefensiveFront.Wide)]
    [InlineData(true, DefensePackage.Base, DefensiveFront.ShortYardage)]
    public void SituationalCardsApplyTheirPersonnelAndFront(bool goalLine, DefensePackage package, DefensiveFront front)
    {
        var session = AgainstCpu(goalLine ? new(99, 1, 1) : new(50));
        session.Update(0, new(Browser: new(Toggle: true)));
        if (goalLine) Assert.Equal(session.Drive.Calls.Count + 1, session.DefensiveBrowserOrder.First());
        else
        {
            session.Update(0, new(Browser: new(Jump: 1)));
            session.Update(0, new(Browser: new(Move: -1)));
        }
        session.Update(0, new(Browser: new(Select: true)));
        Assert.Null(session.DefensiveBrowserCursor);
        Assert.Equal(package, session.Drive.CompiledPlan!.Package);
        Assert.Equal(front, session.Drive.CompiledPlan.Front);
        Assert.False(session.Drive.Live);
    }
}
