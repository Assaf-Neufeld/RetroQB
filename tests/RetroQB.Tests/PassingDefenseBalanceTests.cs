using System.Numerics;
using RetroQB.Core;
using RetroQB.Data;
using RetroQB.Development;
using RetroQB.Entities;
using RetroQB.Gameplay;
using RetroQB.Gameplay.Controllers;
using RetroQB.Gameplay.Defense;

namespace RetroQB.Tests;

public sealed class PassingDefenseBalanceTests
{
    [Theory]
    [InlineData(0, 6)] [InlineData(5, 7)] [InlineData(-6, 9)]
    public void ReachableHelpKeepsFastVerticalTrailOnTheBallSide(float x, float y)
    {
        var receiver = new ObservedReceiver(new(0), new(6, 75), new(x, y), ReleaseDirection.Upfield,
            true, false, false, false, 1);
        var target = CoverageLeverage.Target(receiver, new(26, 55), 1, protectTop: true, reachableHelp: true);
        Assert.True(target.Y < receiver.Position.Y);
    }

    [Theory]
    [InlineData(30)] [InlineData(60)] [InlineData(120)]
    public void SustainedPassContactCanBeShedAndDoubleTeamsDelayTheWin(int hz)
    {
        float single = FirstWin(hz, 1, 1), doubled = FirstWin(hz, 2, 1), strong = FirstWin(hz, 1, 1.4f);
        Assert.InRange(single, 1, 3);
        Assert.True(doubled > single * 1.5f);
        Assert.True(strong < single * .8f);
    }

    private static float FirstWin(int hz, int blockers, float rush)
    {
        var defender = new Defender(new(25, 42), DefensivePosition.DL, DefenderSlot.DT1,
            new DefensiveTeamAttributes { PassRushAbility = rush }) { IsRusher = true };
        var start = defender.Position;
        for (int frame = 0; frame < hz * 10; frame++)
        {
            BlockingUtils.ResetDefenderBlockingState([defender], 1f / hz);
            for (int i = 0; i < blockers; i++) defender.PassRush.Contact(1.5f);
            Assert.Equal(start, defender.Position); // A contest never teleports a defender through protection.
            if (defender.PassRush.Won) return frame / (float)hz;
        }
        throw new InvalidOperationException("No pass-rush win.");
    }

    [Fact]
    public void RunContactsAndZeroDeltaDoNotAdvancePassRushContest()
    {
        var defender = new Defender(new(25, 42), DefensivePosition.DL, DefenderSlot.DT1) { IsRusher = true };
        for (int frame = 0; frame < 600; frame++)
        {
            BlockingUtils.ResetDefenderBlockingState([defender], 1f / 60);
            BlockingUtils.RegisterBlockContact(defender);
        }
        Assert.False(defender.PassRush.Won);
        for (int frame = 0; frame < 600; frame++)
        {
            defender.PassRush.Contact(1);
            BlockingUtils.ResetDefenderBlockingState([defender], 0);
        }
        Assert.False(defender.PassRush.Won);
        Assert.False(new Defender(defender.Position, defender.PositionRole, defender.Slot).PassRush.Won);
    }

    [Fact]
    public void ReachableSafetyProducesTrailAndUnreachableSafetyPreservesOwnTop()
    {
        var (plan, offense, defenders) = DefensiveRuntimeTests.Setup();
        var receiver = offense.Receivers[0]; receiver.Position = new(26, 66);
        var corner = defenders.Single(d => d.Slot == DefenderSlot.CB1); corner.Position = new(26, 69);
        var safety = defenders.Single(d => d.Slot == DefenderSlot.FS); safety.Position = new(26, 70);
        var runtime = new DefensiveRuntime(plan);
        for (int i = 0; i < 15; i++)
        { receiver.Position += new Vector2(0, .08f); runtime.Decide(DefensiveRuntimeTests.Sight(offense, defenders), .02f); }
        var trail = runtime.Current!.Decisions.Single(i => i.Actor == corner.Slot);
        Assert.Contains("ReachableHelp;", trail.Reason);
        Assert.True(trail.Target.Y < receiver.Position.Y);
        Assert.True(runtime.Current.Decisions.Single(i => i.Actor == safety.Slot).Target.Y > receiver.Position.Y);
        safety.Position = new(2, 100);
        var alone = runtime.Decide(DefensiveRuntimeTests.Sight(offense, defenders), .02f)!.Decisions.Single(i => i.Actor == corner.Slot);
        Assert.Contains("NoReachableHelp;", alone.Reason);
        Assert.True(alone.Target.Y > receiver.Position.Y);
    }

    [Theory]
    [InlineData("def.cover1")] [InlineData("def.cover2-man")] [InlineData("def.cover3")]
    [InlineData("def.cover2-zone")] [InlineData("def.cover4")] [InlineData("def.cover3-match.v2")]
    [InlineData("def.quarters-match.v2")]
    public void SettledReceiverIsCoveredFromTheQuarterbacksSide(string call)
    {
        var (plan, offense, defenders) = DefensiveRuntimeTests.Setup(call);
        var receiver = offense.Receivers[0]; receiver.Position = new(receiver.Position.X, 78);
        var runtime = new DefensiveRuntime(plan);
        for (int i = 0; i < 40; i++) runtime.Decide(DefensiveRuntimeTests.Sight(offense, defenders), .02f);
        var owner = runtime.Current!.Decisions.Single(i => i.Primary == new ReceiverId(receiver.Index));
        Assert.True(owner.Target.Y < receiver.Position.Y, $"{call}: target={owner.Target}, receiver={receiver.Position}");
        Assert.True(Vector2.Dot(owner.Target - receiver.Position, offense.Qb.Position - receiver.Position) > 0);
    }

    [Theory]
    [InlineData(30)] [InlineData(60)] [InlineData(120)]
    public void HoldingTheQuarterbackAllowsPhysicalFrontFourPressure(int hz)
    {
        var user = TeamCatalog.Get("ballers"); var opponent = TeamCatalog.Get("crimson-rush");
        var drive = new DefensiveDrive(new ScriptedInput(), 101, fixedCall: "pass.four-verts",
            match: new(user, opponent, user.Id, start: new(50)), engine: DefensiveEngineMode.Production);
        Assert.True(drive.SelectCompiledDefenseForDevelopment("def.cover1"));
        Assert.True(drive.Snap());
        bool shed = false; float nearest = float.MaxValue;
        for (int i = 0; drive.Live && i < hz * 10; i++)
        {
            drive.Update(1f / hz);
            shed |= drive.Actors.Defenders.Any(d => d.PassRush.Won);
            nearest = MathF.Min(nearest, drive.Actors.Defenders.Where(d => d.PositionRole is DefensivePosition.DE or DefensivePosition.DL)
                .Min(d => Vector2.Distance(d.Position, drive.Actors.Qb.Position)));
        }
        Assert.True(shed, $"No shed after {drive.LiveSeconds:0.00}s; result={drive.LastResult?.Event.Reason}, distance={nearest:0.00}; "
            + string.Join("; ", drive.Actors.Defenders.Where(d => d.IsRusher).Select(d => $"{d.Slot}:{d.Position}:blocked={d.IsBeingBlocked}")));
        Assert.True(nearest < 4, $"Front four never reached the QB: {nearest:0.00} yards");
        Assert.Equal(PlayEndReason.Sack, drive.LastResult?.Event.Reason);
    }
}
