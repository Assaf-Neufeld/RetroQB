using System;
using System.Numerics;
using RetroQB.Entities;

namespace RetroQB.Gameplay.Controllers;

/// <summary>
/// Shared blocking utility methods used by both OffensiveLinemanAI and BlockingController.
/// </summary>
public static class BlockingUtils
{
    /// <summary>
    /// Resets per-frame blocking state for all defenders.
    /// </summary>
    public static void ResetDefenderBlockingState(IReadOnlyList<Defender> defenders, float dt = 0)
    {
        foreach (var defender in defenders)
        {
            defender.PassRush.BeginFrame(defender, dt);
            defender.IsBeingBlocked = false;
            defender.ActiveBlockersCount = 0;
        }
    }

    /// <summary>
    /// Registers that a blocker has made active contact with this defender.
    /// </summary>
    public static void RegisterBlockContact(Defender defender)
    {
        defender.ActiveBlockersCount++;
        defender.IsBeingBlocked = true;
    }

    /// <summary>
    /// Returns a strong effectiveness multiplier when a defender is double-teamed.
    /// </summary>
    public static float GetDoubleTeamEffectiveness(Defender defender)
    {
        return defender.ActiveBlockersCount >= 2 ? 2.4f : 1f;
    }

    /// <summary>
    /// Normalizes a vector, returning Vector2.Zero if the vector is too short.
    /// </summary>
    public static Vector2 SafeNormalize(Vector2 vector)
    {
        return vector.LengthSquared() > 0.001f ? Vector2.Normalize(vector) : Vector2.Zero;
    }

    public static Defender? GetClosestDefender(
        IReadOnlyList<Defender> defenders,
        Vector2 position,
        float maxDistance,
        bool preferRushers)
    {
        Defender? closest = preferRushers
            ? GetClosestDefenderCore(defenders, position, maxDistance, onlyRushers: true)
            : null;

        return closest ?? GetClosestDefenderCore(defenders, position, maxDistance, onlyRushers: false);
    }

    private static Defender? GetClosestDefenderCore(
        IReadOnlyList<Defender> defenders,
        Vector2 position,
        float maxDistance,
        bool onlyRushers)
    {
        Defender? closest = null;
        float bestDistSq = maxDistance * maxDistance;

        foreach (var defender in defenders)
        {
            if (onlyRushers && !defender.IsRusher)
            {
                continue;
            }

            float distSq = Vector2.DistanceSquared(position, defender.Position);
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                closest = defender;
            }
        }

        return closest;
    }

    /// <summary>
    /// Calculates how much a defender should slow down when being blocked.
    /// </summary>
    public static float GetDefenderSlowdown(float blockMultiplier, float baseSlow)
    {
        float bonus = Math.Clamp(blockMultiplier - 1f, -0.6f, 0.6f);
        float adjusted = baseSlow - bonus * 0.06f;
        return Math.Clamp(adjusted, 0.05f, 0.22f);
    }

    /// <summary>
    /// Calculates a boost factor for block shedding based on proximity to the ball carrier.
    /// Defenders closer to the ball carrier shed blocks more easily.
    /// </summary>
    public static float GetTackleShedBoost(Vector2 defenderPosition, Vector2? ballCarrierPosition)
    {
        if (ballCarrierPosition == null) return 0f;

        float distance = Vector2.Distance(defenderPosition, ballCarrierPosition.Value);
        const float shedRange = 6.0f;
        if (distance >= shedRange) return 0f;

        float t = 1f - (distance / shedRange);
        return Math.Clamp(t, 0f, 1f);
    }

    public static bool IsSweepConcept(RunConcept runConcept)
    {
        return runConcept == RunConcept.Sweep;
    }

    public static bool IsStretchConcept(RunConcept runConcept)
    {
        return runConcept == RunConcept.Stretch;
    }

    public static bool IsCounterConcept(RunConcept runConcept)
    {
        return runConcept == RunConcept.Counter;
    }

    public static bool IsDrawConcept(RunConcept runConcept)
    {
        return runConcept == RunConcept.Draw;
    }

    public static bool IsPerimeterRun(RunConcept runConcept)
    {
        return runConcept is RunConcept.Sweep or RunConcept.Stretch;
    }

    /// <summary>
    /// Gets the current ball carrier's position, if any.
    /// </summary>
    public static Vector2? GetBallCarrierPosition(Ball ball, Quarterback qb)
    {
        return ball.State switch
        {
            BallState.HeldByQB => qb.Position,
            BallState.HeldByReceiver => ball.Holder?.Position,
            _ => null
        };
    }

    /// <summary>
    /// Returns true if a run play is active with a running back carrying the ball.
    /// </summary>
    public static bool IsRunPlayActiveWithRunningBack(PlayType selectedPlayType, Ball ball)
    {
        if (selectedPlayType != PlayType.Run) return false;
        if (ball.State != BallState.HeldByReceiver) return false;
        return ball.Holder is Receiver receiver && receiver.IsRunningBack;
    }

    /// <summary>
    /// Returns a normalized drive direction for run blocking.
    /// </summary>
    public static Vector2 GetDriveDirection(int runSide, float xFactor)
    {
        return SafeNormalize(new Vector2(runSide * xFactor, 1f));
    }
}
