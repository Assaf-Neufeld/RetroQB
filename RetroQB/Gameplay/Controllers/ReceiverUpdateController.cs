using System.Numerics;
using RetroQB.AI;
using RetroQB.Core;
using RetroQB.Entities;

namespace RetroQB.Gameplay.Controllers;

/// <summary>
/// Handles per-frame updates for all receivers during active play:
/// route running, controlled receiver movement, man-coverage shakes,
/// ball-tracking adjustments, and automatic blocking transitions.
/// </summary>
public sealed class ReceiverUpdateController
{
    private readonly BlockingController _blockingController;
    private readonly BackfieldController _backfield = new();
    public IReadOnlyDictionary<Entity, Defender> ProtectionAssignments { get; private set; } = new Dictionary<Entity, Defender>();

    public ReceiverUpdateController(BlockingController blockingController)
    {
        _blockingController = blockingController;
    }

    /// <summary>
    /// Updates all receivers for the current frame.
    /// </summary>
    public void UpdateAll(
        IReadOnlyList<Receiver> receivers,
        Quarterback qb,
        Ball ball,
        IReadOnlyList<Defender> defenders,
        Receiver? controlledReceiver,
        Vector2 inputDir,
        bool sprint,
        bool qbPastLos,
        bool isUnderneathManCoverage,
        PlayManager playManager,
        float dt,
        Action<Entity> clampToField, BackfieldController? backfield = null,
        IReadOnlyList<Blocker>? blockers = null, bool suppressTurnBoost = false, DesignedOffenseController? design = null,
        float sprintFraction = 1f)
    {
        var exchange = backfield ?? _backfield;
        if (backfield == null) exchange.Update(playManager.SelectedPlay, ball, qb, receivers, dt);
        bool isRunPlayWithRb = BlockingUtils.IsRunPlayActiveWithRunningBack(playManager.SelectedPlayType, ball);
        bool isBallHeldByReceiver = ball.State == BallState.HeldByReceiver;
        bool isPassCompletion = isBallHeldByReceiver && !isRunPlayWithRb;
        int selectedReceiver = playManager.SelectedReceiver;

        foreach (var receiver in receivers) receiver.AssignmentElapsed += MathF.Max(0, dt);
        var line = blockers ?? Array.Empty<Blocker>();
        var protection = PassProtectionPlanner.AssignAll(line, receivers, defenders, playManager.SelectedPlay, exchange.OpeningComplete, design);
        bool released = false;
        foreach (var receiver in receivers)
        {
            var assignment = playManager.SelectedPlay.Assignments[receiver.Slot];
            if (receiver.IsBlocking && assignment.Role == AssignmentRole.Route && assignment.ReleaseAfterSeconds > 0
                && !exchange.ControlsParticipant(receiver.Slot)
                && (ball.State != BallState.HeldByQB || PassProtectionPlanner.CanRelease(receiver, assignment, qb.Position, defenders, protection)))
            {
                receiver.IsBlocking = false;
                receiver.BlockingState.Reset();
                released = true;
            }
        }
        ProtectionAssignments = released
            ? PassProtectionPlanner.AssignAll(line, receivers, defenders, playManager.SelectedPlay, exchange.OpeningComplete, design) : protection;

        foreach (var receiver in receivers)
        {
            bool isBallCarrier = isBallHeldByReceiver && ball.Holder == receiver;
            if (exchange.ControlsParticipant(receiver.Slot))
            {
                exchange.MoveParticipant(receiver, qb, dt);
                continue;
            }

            if (ShouldBlockReceiver(receiver, isRunPlayWithRb, isBallHeldByReceiver, isBallCarrier, controlledReceiver))
            {
                _blockingController.UpdateBlockingReceiver(
                    receiver, qb, ball, defenders,
                    playManager.SelectedPlay, playManager.SelectedPlayType,
                    playManager.LineOfScrimmage, dt,
                    (pos, radius, preferRushers) => BlockingUtils.GetClosestDefender(defenders, pos, radius, preferRushers),
                    clampToField, ProtectionAssignments, design?.SkillJob(receiver.Slot), design?.EscortOrigin(ball, playManager.LineOfScrimmage));
                continue;
            }

            // After a pass completion, non-blocking receivers flow toward the ball carrier.
            if (isPassCompletion && !isBallCarrier && receiver != controlledReceiver)
            {
                UpdateReceiverTrackingBallCarrier(receiver, ball.Holder!);
                continue;
            }

            if (receiver == controlledReceiver)
            {
                UpdateControlledReceiver(receiver, inputDir, sprint ? sprintFraction : 0, isRunPlayWithRb, suppressTurnBoost);
                continue;
            }

            UpdateRouteReceiver(receiver, ball, defenders, qbPastLos, isUnderneathManCoverage, selectedReceiver, dt);
        }

        // Plan every receiver's movement before steering or integrating any of them.
        // Crossing routes must see the same positions and intended velocities.
        TeammateAvoidance.Apply(receivers, qb, blockers ?? Array.Empty<Blocker>(), controlledReceiver, exchange, dt);
        foreach (var receiver in receivers)
        {
            receiver.Update(dt);
            clampToField(receiver);
        }
    }

    private static bool ShouldBlockReceiver(Receiver receiver, bool isRunPlayWithRb, bool isBallHeldByReceiver, bool isBallCarrier, Receiver? controlledReceiver)
    {
        if (isBallCarrier || receiver == controlledReceiver) return false;
        if (receiver.IsBlocking)
        {
            return true;
        }

        if (isBallCarrier || receiver == controlledReceiver || receiver.IsRunningBack || receiver.IsTightEnd)
        {
            return false;
        }

        return isRunPlayWithRb || isBallHeldByReceiver;
    }

    private static void UpdateControlledReceiver(Receiver receiver, Vector2 inputDir, float sprintFraction, bool isRunPlayWithRb, bool suppressTurnBoost)
    {
        float carrierSpeed = receiver.Speed * (1f + .15f * sprintFraction);
        if (isRunPlayWithRb && receiver.IsRunningBack)
        {
            carrierSpeed *= 1.08f;
        }

        Vector2 previousVelocity = receiver.Velocity;
        receiver.Velocity = inputDir * carrierSpeed;

        if (!suppressTurnBoost && isRunPlayWithRb && receiver.IsRunningBack && inputDir.LengthSquared() > 0.001f)
        {
            Vector2 previousDir = previousVelocity.LengthSquared() > 0.001f
                ? Vector2.Normalize(previousVelocity)
                : inputDir;
            float turnDot = Vector2.Dot(previousDir, inputDir);
            if (turnDot < 0.45f)
            {
                receiver.Velocity += inputDir * (carrierSpeed * 0.35f);
            }
        }
    }

    private static void UpdateRouteReceiver(Receiver receiver, Ball ball, IReadOnlyList<Defender> defenders, bool qbPastLos, bool isUnderneathManCoverage, int selectedReceiver, float dt)
    {
        if (qbPastLos) RouteRunner.RequestScramble(receiver);
        RouteRunner.UpdateRoute(receiver, dt);

        if (qbPastLos)
        {
            // Block for scrambling QB
            Defender? target = BlockingUtils.GetClosestDefender(defenders, receiver.Position, Constants.BlockEngageRadius, preferRushers: true);
            if (target != null)
            {
                Vector2 toTarget = BlockingUtils.SafeNormalize(target.Position - receiver.Position);
                receiver.Velocity = toTarget * (receiver.Speed * 0.9f);
            }
        }
        else if (ball.State == BallState.InAir && receiver.Eligible && receiver.Index == selectedReceiver)
        {
            AdjustReceiverToBall(receiver, ball);
        }
        else if (isUnderneathManCoverage && receiver.Eligible && receiver.Velocity.LengthSquared() > 0.001f)
        {
            Defender? manDefender = defenders.FirstOrDefault(d => d.CoverageReceiverIndex == receiver.Index);
            if (manDefender != null && manDefender.PositionRole == DefensivePosition.DB)
            {
                if (receiver.PositionRole == OffensivePosition.WR)
                {
                    float shakeSkill = receiver.TeamAttributes.GetReceiverSkill(receiver.Slot);
                    ApplyManCoverageShake(receiver, manDefender, shakeSkill);
                }
            }
        }
    }

    private static void ApplyManCoverageShake(Receiver receiver, Defender defender, float shakeSkill)
    {
        float skillThreshold = 0.62f;
        if (shakeSkill < skillThreshold)
        {
            return;
        }

        Vector2 toDefender = defender.Position - receiver.Position;
        float distSq = toDefender.LengthSquared();
        if (distSq < 0.001f)
        {
            return;
        }

        float triggerDistance = 2.4f;
        if (distSq > triggerDistance * triggerDistance)
        {
            return;
        }

        Vector2 baseDir = receiver.Velocity.LengthSquared() > 0.001f
            ? Vector2.Normalize(receiver.Velocity)
            : new Vector2(0, 1);
        Vector2 toDefNorm = Vector2.Normalize(toDefender);
        float frontDot = Vector2.Dot(baseDir, toDefNorm);
        if (frontDot < 0.65f)
        {
            return;
        }

        float skillScale = Math.Clamp((shakeSkill - skillThreshold) / (0.92f - skillThreshold), 0.25f, 1.0f);
        Vector2 lateral = new Vector2(-baseDir.Y, baseDir.X);
        float awaySign = MathF.Sign(Vector2.Dot(lateral, receiver.Position - defender.Position));
        if (awaySign == 0)
        {
            awaySign = receiver.RouteSide != 0 ? receiver.RouteSide : 1;
        }

        Vector2 shakeDir = baseDir * (0.65f + 0.1f * skillScale) + lateral * (0.75f * awaySign * skillScale);
        if (shakeDir.LengthSquared() > 0.001f)
        {
            shakeDir = Vector2.Normalize(shakeDir);
        }

        receiver.Velocity = shakeDir * receiver.Speed;
    }

    private static void AdjustReceiverToBall(Receiver receiver, Ball ball)
    {
        Vector2 routeVelocity = receiver.Velocity;
        Vector2 predictedLanding = ball.GetPredictedLanding();
        float flightProgress = ball.GetFlightProgress();

        Vector2 ballPath = predictedLanding - ball.Position;
        Vector2 targetPos;

        // Track the nearest reachable point on the remaining ball path.
        // This makes receivers react to where the ball is actually going,
        // not just where their route would have taken them.
        if (ballPath.LengthSquared() > 0.001f)
        {
            float pathLenSq = ballPath.LengthSquared();
            float along = Vector2.Dot(receiver.Position - ball.Position, ballPath) / pathLenSq;
            along = Math.Clamp(along, 0f, 1f);
            Vector2 closestOnPath = ball.Position + ballPath * along;

            float lateBias = Math.Clamp(flightProgress * 0.85f, 0f, 1f);
            targetPos = Vector2.Lerp(closestOnPath, predictedLanding, lateBias);
        }
        else
        {
            targetPos = ball.Position;
        }

        Vector2 toTarget = targetPos - receiver.Position;
        float distToTarget = toTarget.Length();
        if (distToTarget > 0.001f)
        {
            toTarget /= distToTarget;
        }

        const float progressThreshold = 0.20f;
        const float distanceStartAdjust = 14f;
        const float distanceHardAdjust = 5f;

        bool closeEnough = distToTarget <= distanceStartAdjust;
        bool flightReady = flightProgress >= progressThreshold;
        bool inCatchWindow = distToTarget <= Constants.CatchRadius + 1.6f;

        if (!inCatchWindow && !(closeEnough && flightReady))
        {
            return;
        }

        Vector2 baseDir = routeVelocity.LengthSquared() > 0.001f
            ? Vector2.Normalize(routeVelocity)
            : toTarget;

        float distDenominator = Math.Max(0.01f, distanceStartAdjust - distanceHardAdjust);
        float distFactor = 1f - Math.Clamp((distToTarget - distanceHardAdjust) / distDenominator, 0f, 1f);
        float progressFactor = Math.Clamp((flightProgress - progressThreshold) / (1f - progressThreshold), 0f, 1f);
        float adjustWeight = Math.Clamp(distFactor * 0.75f + progressFactor * 0.25f, 0f, 0.92f);

        if (inCatchWindow)
        {
            adjustWeight = Math.Max(adjustWeight, 0.88f);
        }

        Vector2 blendedDir = baseDir * (1f - adjustWeight) + toTarget * adjustWeight;
        if (blendedDir.LengthSquared() > 0.001f)
        {
            blendedDir = Vector2.Normalize(blendedDir);
        }

        float speedMult = 1f + flightProgress * 0.10f;
        receiver.Velocity = blendedDir * (receiver.Speed * speedMult);
    }

    /// <summary>
    /// After a pass completion, non-blocking receivers jog toward the ball carrier.
    /// </summary>
    private static void UpdateReceiverTrackingBallCarrier(Receiver receiver, Entity ballCarrier)
    {
        Vector2 trackDir = GetTrackDirectionToward(receiver.Position, ballCarrier.Position);
        float trackSpeed = receiver.Speed * 0.75f;
        receiver.Velocity = trackDir * trackSpeed;
    }

    private static Vector2 GetTrackDirectionToward(Vector2 from, Vector2 to)
    {
        Vector2 delta = to - from;
        if (delta.LengthSquared() < 0.001f)
        {
            return Vector2.Zero;
        }

        return Vector2.Normalize(delta);
    }

}
