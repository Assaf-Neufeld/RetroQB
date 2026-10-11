namespace RetroQB.Gameplay;

/// <summary>Shared human/CPU turbo budget, measured only in simulation time.</summary>
public sealed class SprintBurst
{
    public const float Duration = 1.5f;
    public const float RecoveryDuration = 3f;
    public float Remaining { get; private set; } = Duration;
    public float RecoveryRemaining { get; private set; }
    public string Status => RecoveryRemaining > 0 ? $"TURBO: RECHARGE {RecoveryRemaining:0.0}s"
        : $"TURBO: {Remaining:0.0}s";

    public void Reset() { Remaining = Duration; RecoveryRemaining = 0; }

    /// <returns>The fraction of this frame spent sprinting, including burst boundaries.</returns>
    public float Update(bool requested, bool moving, float dt)
    {
        if (!float.IsFinite(dt) || dt < 0) throw new ArgumentOutOfRangeException(nameof(dt));
        if (dt == 0) return 0;
        bool active = requested && moving;
        // Ending even a partial burst requires recovery, preventing repeated taps from bypassing it.
        if (!active && Remaining < Duration && RecoveryRemaining == 0)
            RecoveryRemaining = RecoveryDuration;
        float time = dt, sprintTime = 0;
        while (time > 0)
        {
            if (RecoveryRemaining > 0)
            {
                float recovery = Math.Min(time, RecoveryRemaining);
                time -= recovery;
                RecoveryRemaining -= recovery;
                if (RecoveryRemaining == 0) Remaining = Duration;
            }
            else if (active)
            {
                float burst = Math.Min(time, Remaining);
                sprintTime += burst;
                time -= burst;
                Remaining -= burst;
                if (Remaining == 0) RecoveryRemaining = RecoveryDuration;
            }
            else break;
        }
        return sprintTime / dt;
    }
}
