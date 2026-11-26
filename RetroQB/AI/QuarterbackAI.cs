using System.Numerics;
using RetroQB.Gameplay;

namespace RetroQB.AI;

public sealed record ReceiverRead(int Index, Vector2 Position, Vector2 Velocity, bool Eligible, bool Blocking, float MinimumDepth = 0,
    bool Developed = true, bool Checkdown = true);
public sealed record DefenderRead(Vector2 Position, Vector2 Velocity, bool Engaged = false);
public sealed record QuarterbackObservation(Vector2 Position, float LineOfScrimmage, bool AllowsThrow,
    IReadOnlyList<ReceiverRead> Reads, IReadOnlyList<Vector2> Defenders,
    IReadOnlyList<DefenderRead>? Movement = null, float ThrowSpeed = Constants.BallMaxSpeed)
{
    public int Down { get; init; } = 1;
    public float FirstDownLine { get; init; }
}

/// <summary>Observes public positions and its own read order only. Never receives defensive calls or user input.</summary>
public sealed class QuarterbackAI(float readInterval = .25f)
{
    // Resolve embedded weights during setup, before the first live frame.
    internal QuarterbackTransformer Model { get; set; } = QuarterbackTransformer.Shared;
    internal List<QuarterbackReadLog>? DecisionHistory { get; set; }
    internal double DecisionBudgetMilliseconds { get; set; } = 4;
    private float _elapsed, _nextRead = MathF.Max(.1f, readInterval);
    private int _read;
    public void Reset() { _elapsed = 0; _read = 0; _nextRead = MathF.Max(.1f, readInterval); DecisionHistory?.Clear(); }

    public OffensiveIntent Decide(QuarterbackObservation view, float dt)
    {
        _elapsed += dt;
        if (!view.AllowsThrow) return new(Vector2.Zero);
        float pressure = PressureDistance(view);
        if (_elapsed > 4 && pressure < 6 && MathF.Abs(view.Position.X - Constants.FieldWidth / 2) > 9
            && view.Position.Y <= view.LineOfScrimmage)
            return new(Vector2.Zero, ThrowAway: true);
        if (view.Position.Y <= view.LineOfScrimmage + .1f && _elapsed >= _nextRead && view.Reads.Count > 0)
        {
            _nextRead = _elapsed + MathF.Max(.1f, readInterval);
            int read = _read++ % view.Reads.Count;
            if (QuarterbackDecisionModel.ChooseTarget(view, read, pressure, _elapsed, Model, DecisionHistory, DecisionBudgetMilliseconds) is int target)
                return new(Vector2.Zero, ReceiverIndex: target);
        }
        if (pressure < 4 || _elapsed > 4f || view.Position.Y > view.LineOfScrimmage || view.Reads.Count == 0 && _elapsed > 2.5f)
        {
            float x = view.Defenders.Count == 0 ? 0 : MathF.Sign(view.Position.X - view.Defenders.MinBy(p => Vector2.DistanceSquared(p, view.Position)).X);
            if (view.Position.X < 4) x = 1;
            if (view.Position.X > Constants.FieldWidth - 4) x = -1;
            // Slide away from early pressure while preserving a legal passing window.
            float forward = _elapsed < 3.5f && view.Reads.Count > 0 && view.Position.Y <= view.LineOfScrimmage ? -.25f : 1;
            return new(Vector2.Normalize(new Vector2(x * .7f, forward)), true);
        }
        // Keep active feet: establish depth, then slide toward the current read without crossing the line.
        float depth = view.LineOfScrimmage - view.Position.Y;
        if (depth < 7 && _elapsed < .9f) return new(-Vector2.UnitY, PocketMovement: true);
        if (_elapsed > .5f && view.Reads.Count > 0)
        {
            float targetX = Math.Clamp(view.Reads[_read % view.Reads.Count].Position.X, 13, Constants.FieldWidth - 13);
            float x = MathF.Sign(targetX - view.Position.X);
            float y = depth > 9 ? 1 : depth < 4 ? -1 : 0;
            if (MathF.Abs(targetX - view.Position.X) > 2 || y != 0)
                return new(new Vector2(x, y), PocketMovement: true);
        }
        return new(Vector2.Zero);
    }

    private static float PressureDistance(QuarterbackObservation view)
    {
        float closestSquared = 100 * 100;
        if (view.Movement is { } movement)
        {
            for (int i = 0; i < movement.Count; i++)
            {
                var defender = movement[i];
                if (defender.Engaged) continue;
                var offset = defender.Position - view.Position;
                closestSquared = MathF.Min(closestSquared, offset.LengthSquared());
                closestSquared = MathF.Min(closestSquared, (offset + defender.Velocity * .3f).LengthSquared());
            }
        }
        else
        {
            for (int i = 0; i < view.Defenders.Count; i++)
                closestSquared = MathF.Min(closestSquared, Vector2.DistanceSquared(view.Position, view.Defenders[i]));
        }
        return MathF.Sqrt(closestSquared);
    }

    public static bool IsOpen(Vector2 qb, ReceiverRead receiver, IReadOnlyList<Vector2> defenders)
        => QuarterbackDecisionModel.MeasureWindow(qb, receiver.Position + receiver.Velocity * .25f, defenders, null, 0) > 0;

    public static bool IsOpen(Vector2 qb, ReceiverRead receiver, IReadOnlyList<DefenderRead> defenders, float throwSpeed)
    {
        float travel = QuarterbackDecisionModel.FlightTime(qb, receiver.Position, throwSpeed);
        Vector2 target = receiver.Position + receiver.Velocity * MathF.Min(travel, .5f);
        return QuarterbackDecisionModel.MeasureWindow(qb, target, [], defenders, travel) > 0;
    }
}
