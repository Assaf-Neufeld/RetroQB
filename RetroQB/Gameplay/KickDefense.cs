using System.Numerics;

namespace RetroQB.Gameplay;

public enum KickDefenseCall { ReturnLeft, ReturnRight, PuntBlock, FieldGoalBlock, SafeRush }

public sealed class KickBlockRush(Vector2 start, Vector2 contact, float duration)
{
    private float _elapsed;
    private float _jumpAt = float.NegativeInfinity;
    public float Progress => Math.Min(1, _elapsed / duration);
    public Vector2 Position => Vector2.Lerp(start, contact, Progress);
    public bool InWindow => Progress >= .72f && Progress < 1;

    public bool Update(float dt, bool jump)
    {
        if (jump && InWindow) _jumpAt = _elapsed;
        _elapsed += dt;
        return Progress >= 1 && duration - _jumpAt <= duration * .28f;
    }
}
