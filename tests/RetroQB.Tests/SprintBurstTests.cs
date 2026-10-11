using System.Numerics;
using RetroQB.Core;
using RetroQB.Data;
using RetroQB.Development;
using RetroQB.Entities;
using RetroQB.Gameplay;
using RetroQB.Gameplay.Controllers;

namespace RetroQB.Tests;

public sealed class SprintBurstTests
{
    [Theory]
    [InlineData(1f / 30)]
    [InlineData(1f / 60)]
    [InlineData(1f / 120)]
    [InlineData(9f)]
    public void HoldingTurboHasSameBurstBudgetAcrossFrameRates(float frame)
    {
        var turbo = new SprintBurst();
        float elapsed = 0, boosted = 0;
        while (elapsed < 9f)
        {
            float dt = Math.Min(frame, 9f - elapsed);
            boosted += turbo.Update(true, true, dt) * dt;
            elapsed += dt;
        }
        Assert.InRange(boosted, 2.999f, 3.001f);
    }

    [Fact]
    public void BurstEndsEarlyAndCannotBeRestartedByTappingOrStandingStill()
    {
        var turbo = new SprintBurst();
        Assert.Equal(0, turbo.Update(true, false, 5));
        Assert.Equal(SprintBurst.Duration, turbo.Remaining);
        Assert.Equal(1, turbo.Update(true, true, .5f));
        Assert.Equal(0, turbo.Update(false, true, .1f));
        Assert.Equal(0, turbo.Update(true, true, 2.8f));
        Assert.InRange(turbo.RecoveryRemaining, .099f, .101f);
        // Pausing cannot consume or refill a burst, or begin early recovery.
        var remaining = turbo.RecoveryRemaining;
        Assert.Equal(0, turbo.Update(false, false, 0));
        Assert.Equal(remaining, turbo.RecoveryRemaining);
        turbo.Update(false, false, .2f);
        Assert.Equal(1, turbo.Update(true, true, .5f));
        turbo.Reset();
        Assert.Equal(SprintBurst.Duration, turbo.Remaining);
        Assert.Equal(0, turbo.RecoveryRemaining);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HumanAndCpuQuarterbackAndReceiverLoseTurboDuringRecharge(bool cpu)
    {
        var manager = new PlayManager();
        var actors = new FormationFactory().CreateFormation(manager.SelectedPlay, manager.LineOfScrimmage);
        var input = new ScriptedInput { Frame = new(Movement: Vector2.UnitY, Sprint: true) };
        var execution = new PlayExecutionController(input, new BlockingController())
        {
            Control = new(cpu), CpuIntent = new(Vector2.UnitY, true)
        };
        void Step(float dt) => execution.UpdatePlay(actors.Qb, actors.Ball, actors.Receivers, [], [], manager,
            false, false, false, _ => { }, dt);
        Step(.5f);
        Assert.Equal(actors.Qb.TeamAttributes.GetQbSprintSpeed(), actors.Qb.Velocity.Length(), 3);
        Step(1f);
        Step(.1f);
        Assert.Equal(actors.Qb.TeamAttributes.GetQbMaxSpeed(), actors.Qb.Velocity.Length(), 3);
        var receiver = actors.Receivers.First(r => r.Slot == ReceiverSlot.WR1);
        receiver.IsBlocking = false;
        actors.Ball.SetHeld(receiver, BallState.HeldByReceiver);
        Step(.1f);
        Assert.Equal(receiver.Speed, receiver.Velocity.Length(), 3);
        Assert.True(execution.OffenseSprint.RecoveryRemaining > 2.7f);
        execution.Reset();
        Step(.1f);
        Assert.Equal(receiver.Speed * 1.15f, receiver.Velocity.Length(), 3);
    }

    [Fact]
    public void ControlledLinebackerUsesHumanShiftIndependentlyOfCpuSprint()
    {
        var manager = new PlayManager();
        var actors = new FormationFactory().CreateFormation(manager.SelectedPlay, manager.LineOfScrimmage);
        var defender = new Defender(new(10, 80), DefensivePosition.LB, DefenderSlot.MLB);
        var input = new ScriptedInput { Frame = new(Movement: Vector2.UnitX, Sprint: true) };
        var execution = new PlayExecutionController(input, new BlockingController())
        {
            Control = new(true), CpuIntent = new(Vector2.Zero, false)
        };
        void Step(float dt) => execution.UpdatePlay(actors.Qb, actors.Ball, actors.Receivers, [defender], [], manager,
            false, false, false, _ => { }, dt);
        Step(.5f);
        Assert.Equal(defender.Speed * manager.DefenderSpeedMultiplier * 1.15f, defender.Velocity.Length(), 3);
        Step(1f);
        Step(.1f);
        Assert.Equal(defender.Speed * manager.DefenderSpeedMultiplier, defender.Velocity.Length(), 3);
        Assert.Equal(SprintBurst.Duration, execution.OffenseSprint.Remaining);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void HumanAndCpuKickReturnersUseShortBursts(bool kickoff, bool userReceiving)
    {
        var kick = new SpecialTeamsPlay(kickoff, 35, new Random(101));
        kick.Start();
        while (kick.Phase is SpecialTeamsPhase.Snap or SpecialTeamsPhase.Flight)
            kick.Update(1f / 120, Vector2.Zero, false, userReceiving);
        Assert.Equal(SpecialTeamsPhase.Return, kick.Phase);
        // Keep the return away from contact/end zones to inspect sustained movement.
        for (int tick = 0; tick < 210; tick++)
        {
            kick.Returner.Position = new(25, 80);
            kick.Kicker.Position = new(25, 5);
            for (int i = 0; i < kick.Coverage.Count; i++) kick.Coverage[i].Position = new(3 + i * 4, 5);
            for (int i = 0; i < kick.Blockers.Count; i++) kick.Blockers[i].Position = new(3 + i * 4, 40);
            kick.Update(1f / 120, -Vector2.UnitY, true, userReceiving);
            Assert.Equal(SpecialTeamsPhase.Return, kick.Phase);
            if (tick == 30) Assert.Equal(9, kick.Returner.Velocity.Length(), 3);
        }
        Assert.Equal(7.3f, kick.Returner.Velocity.Length(), 3);
        Assert.True(kick.ReturnSprint.RecoveryRemaining > 2.7f);
    }
}
