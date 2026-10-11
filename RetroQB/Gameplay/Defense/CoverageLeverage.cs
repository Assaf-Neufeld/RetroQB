using System.Numerics;

namespace RetroQB.Gameplay.Defense;

/// <summary>Positions coverage from visible motion and the QB, without reading the route or throw target.</summary>
internal static class CoverageLeverage
{
    internal static bool MovingDownfield(ObservedReceiver receiver)
        => receiver.Velocity.Y > 1f && receiver.Velocity.Y > MathF.Abs(receiver.Velocity.X);

    internal static Vector2 Target(ObservedReceiver receiver, Vector2 quarterback, float insideSide,
        bool protectTop, bool reachableHelp = false)
    {
        // Projection compensates for motor arrival/turning; it is not a permanent cushion.
        Vector2 target = receiver.Position + receiver.Velocity * .22f;
        if (MovingDownfield(receiver) && protectTop && !reachableHelp)
            return target + new Vector2(insideSide * .6f, 2.5f);

        // Trail with actual help, and undercut crosses/curls from the passer's side.
        Vector2 toQuarterback = quarterback - receiver.Position;
        Vector2 ballSide = toQuarterback.LengthSquared() > .01f ? Vector2.Normalize(toQuarterback) : -Vector2.UnitY;
        float trail = MovingDownfield(receiver) ? 1.2f : 2.2f;
        target += ballSide * trail + new Vector2(insideSide * .35f, 0);
        if (MovingDownfield(receiver)) target.Y = MathF.Min(target.Y, receiver.Position.Y - .35f);
        return target;
    }
}
