using System.Numerics;
using RetroQB.Core;
using RetroQB.Data;
using RetroQB.Entities;
using RetroQB.Gameplay;
using RetroQB.Gameplay.Defense;
using RetroQB.Routes;

namespace RetroQB.Tests;

public sealed class Cover3DeepCarryTests
{
    [Theory]
    [InlineData(30, false)] [InlineData(60, false)] [InlineData(120, false)]
    [InlineData(30, true)] [InlineData(60, true)] [InlineData(120, true)]
    public void BootlegDeepReceiverReclaimsHisThirdFromRemoteShortCrosser(int hz, bool flipped)
    {
        var play = PlayResolver.Resolve(PlaybookBuilder.BuildCatalog()["pass.pistol-twins.bootleg"], flipped);
        var offense = new FormationFactory().CreateFormation(play, 60);
        RouteAssigner.AssignRoutes(offense.Receivers, play);
        var plan = DefensivePlanCompiler.Compile(OffensiveAlignmentSnapshot.From(offense, 60), DefensiveCallDefinition.Get("def.cover3"));
        var runtime = new DefensiveRuntime(plan);
        var defenders = plan.Assignments.Select(a => new Defender(a.Alignment, a.PositionRole, a.ActorId)).ToList();
        var coverageActors = defenders.Where(d => plan.Assignments.Single(a => a.ActorId == d.Slot).Pass is ZoneResponsibility).ToArray();
        // Hold the QB in the pocket and isolate coverage from rush/contact timing
        // so the route combination reaches the failed-handoff conflict.
        for (int tick = 0; tick < hz * 8; tick++)
        {
            var frame = runtime.Decide(DefensiveRuntimeTests.Sight(offense, defenders), 1f / hz)!;
            Assert.Equal(frame.Decisions.Count(d => d.Primary != null), frame.Decisions.Where(d => d.Primary != null).Select(d => d.Primary).Distinct().Count());
            foreach (var d in coverageActors)
            {
                d.Velocity = DefenderMotor.Velocity(frame.Observation.Visible.Defenders.Single(a => a.Id == d.Slot),
                    frame.Decisions.Single(a => a.Actor == d.Slot), frame.Observation.Visible.Defenders, 1, 1f / hz);
                d.Update(1f / hz); d.Position = DefenderMotor.Clamp(d.Position);
            }
            foreach (var r in offense.Receivers.Where(r => !r.IsBlocking))
            {
                RouteRunner.UpdateRoute(r, 1f / hz); r.Update(1f / hz); r.Position = DefenderMotor.Clamp(r.Position);
            }
        }
        var deep = offense.Receivers.Single(r => r.Index == 0);
        var corner = defenders.Single(d => d.Slot == (flipped ? DefenderSlot.CB2 : DefenderSlot.CB1));
        var intent = runtime.Current!.Decisions.Single(d => d.Actor == corner.Slot);
        Assert.True(deep.Position.Y > 100);
        Assert.Equal(new ReceiverId(deep.Index), intent.Primary);
        var observed = runtime.Current.Observation.Receivers.Single(r => r.Id == intent.Primary);
        if (CoverageLeverage.MovingDownfield(observed)) Assert.True(intent.Target.Y >= deep.Position.Y);
        else Assert.True(intent.Target.Y < deep.Position.Y); // A settled deep route should be contested from the ball side.
        Assert.True(corner.Position.Y > 90, $"Corner stayed at {corner.Position} while the receiver reached {deep.Position}.");
    }
}
