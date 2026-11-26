using System.Numerics;
using System.Diagnostics;

namespace RetroQB.AI;

/// <summary>Builds legal candidates and ranks their action tokens with a trained transformer.</summary>
internal static class QuarterbackDecisionModel
{
    internal static int? ChooseTarget(QuarterbackObservation view, int currentRead, float pressure, float elapsed,
        QuarterbackTransformer? model = null, List<QuarterbackReadLog>? history = null, double budgetMilliseconds = 4)
    {
        model ??= QuarterbackTransformer.Shared;
        long started = Stopwatch.GetTimestamp();
        long deadline = budgetMilliseconds == double.PositiveInfinity ? long.MaxValue
            : started + (long)(Math.Max(0, budgetMilliseconds) * Stopwatch.Frequency / 1000);
        List<QuarterbackCandidateLog>? candidates = history == null ? null : new();
        bool timedOut = false;
        float urgency = Math.Clamp((6 - pressure) / 4, 0, 1);
        float bestScore = 0;
        Span<int> tokens = stackalloc int[QuarterbackTransformer.Length];
        int? bestTarget = null;
        int count = urgency > 0 ? view.Reads.Count : 1;
        for (int offset = 0; offset < count; offset++)
        {
            var read = view.Reads[(currentRead + offset) % view.Reads.Count];
            bool inProgression = offset == 0;
            if ((!inProgression && !read.Checkdown) || !read.Eligible || read.Blocking || !read.Developed
                || read.Position.Y < view.LineOfScrimmage + read.MinimumDepth) continue;

            float flight = FlightTime(view.Position, read.Position, view.ThrowSpeed);
            var target = read.Position + read.Velocity * (view.Movement == null ? .25f : MathF.Min(flight, .5f));
            float window = MeasureWindow(view.Position, target, view.Defenders, view.Movement, flight);
            if (window <= 0) continue;

            float flightRisk = (flight - .1f) / .8f;
            QuarterbackTransformer.Encode(tokens, urgency, Math.Clamp((elapsed - 2) / 2, 0, 1), window,
                flightRisk, inProgression, read.Checkdown,
                view.Down >= 3 && view.FirstDownLine > view.LineOfScrimmage, view.FirstDownLine - target.Y);
            float score;
            try { score = timedOut ? FallbackScore(tokens) : model.Evaluate(tokens, deadline); }
            catch (TimeoutException)
            {
                timedOut = true;
                // Restart this small candidate list so one decision uses one scoring policy.
                bestScore = 0;
                bestTarget = null;
                candidates?.Clear();
                offset = -1;
                continue;
            }
            if (!float.IsFinite(score)) continue;
            candidates?.Add(new(read.Index, tokens.ToArray(), score));
            if (score > bestScore)
            {
                bestScore = score;
                bestTarget = read.Index;
            }
        }
        if (history is { Count: < 256 })
            history.Add(new(elapsed, bestTarget, candidates!.ToArray(),
                Stopwatch.GetElapsedTime(started).TotalMilliseconds, timedOut));
        return bestTarget;
    }

    // The small teaching policy is also the bounded fallback when the neural read expires.
    private static float FallbackScore(ReadOnlySpan<int> tokens)
    {
        float urgency = (tokens[1] - 1) / 16f;
        float time = (tokens[2] - 18) / 16f;
        float window = (tokens[3] - 35) / 4f;
        float flight = (tokens[4] - 52) / 16f;
        float shortfall = (tokens[8] - 75) / 16f;
        float wait = .9f - .55f * urgency - .2f * time;
        float pass = .65f + .5f * window - (.55f + .55f * urgency) * flight
            + (tokens[5] == 70 ? .2f : -.35f) + (tokens[6] == 72 ? .6f * urgency : 0);
        if (tokens[7] == 74) pass += shortfall == 0 ? .35f : -.65f * shortfall;
        return 3 * (pass - wait);
    }

    internal static float FlightTime(Vector2 qb, Vector2 receiver, float throwSpeed) =>
        Math.Clamp(Vector2.Distance(qb, receiver) / MathF.Max(10, throwSpeed), .1f, .9f);

    // Signed clearance beyond the defender's catch and crossing radii.
    // Cap the reward once the passing window is comfortably open.
    internal static float MeasureWindow(Vector2 qb, Vector2 target, IReadOnlyList<Vector2> positions,
        IReadOnlyList<DefenderRead>? movement, float flight)
    {
        const float maxWindow = 4;
        float catchRadius = movement == null ? 2.8f : 3.4f;
        float laneRadius = movement == null ? 2.2f : 2.6f;
        float catchSquared = (catchRadius + maxWindow) * (catchRadius + maxWindow);
        float laneSquared = (laneRadius + maxWindow) * (laneRadius + maxWindow);
        var lane = target - qb;
        float lengthSquared = lane.LengthSquared();
        float catchTime = MathF.Min(flight, .6f);
        int count = movement?.Count ?? positions.Count;
        for (int i = 0; i < count; i++)
        {
            var position = movement == null ? positions[i] : movement[i].Position;
            var velocity = movement == null ? Vector2.Zero : movement[i].Velocity;
            catchSquared = MathF.Min(catchSquared, Vector2.DistanceSquared(position + velocity * catchTime, target));

            float t = lengthSquared < .01f ? 1 : Math.Clamp(Vector2.Dot(position - qb, lane) / lengthSquared, 0, 1);
            // Deep throws can arc over underneath defenders.
            if (t >= .12f && !(lengthSquared > 14 * 14 && t < .65f))
            {
                var crossing = position + velocity * MathF.Min(flight * t, .5f);
                laneSquared = MathF.Min(laneSquared, Vector2.DistanceSquared(crossing, qb + lane * t));
            }
        }
        return MathF.Min(MathF.Sqrt(catchSquared) - catchRadius, MathF.Sqrt(laneSquared) - laneRadius);
    }
}
