using RetroQB.Entities;

namespace RetroQB.Gameplay.Controllers;

/// <summary>A timed contact contest, shared by line and skill protection. A win still requires physical penetration.</summary>
internal sealed class PassRushContest
{
    private float _progress, _winRemaining, _resistance, _lastResistance = 1, _contactGap = float.PositiveInfinity;
    private int _contacts;
    private int _lastContacts = 1;
    internal bool Won => _winRemaining > 0;
    internal float HoldScale => Won ? .15f : 1f;
    internal float SpeedRetention => Won ? .98f : 0f;

    internal void BeginFrame(Defender defender, float dt)
    {
        if (dt <= 0) return;
        if (_contacts > 0)
        { _lastResistance = _resistance; _lastContacts = _contacts; _contactGap = 0; }
        else _contactGap += dt;
        if (!defender.IsRusher) { _progress = 0; _winRemaining = 0; }
        else if (Won) _winRemaining = MathF.Max(0, _winRemaining - dt);
        // Contact push can separate the pair for a few frames without ending the engagement.
        else if (_contactGap < .25f)
        {
            float skill = defender.TeamAttributes.PassRushAbility * defender.BlockShedMultiplier
                * MathF.Sqrt(defender.TeamAttributes.GetPositionBlockShedMultiplier(defender.PositionRole));
            float resistance = _lastResistance * (_lastContacts >= 2 ? 1.8f : 1f);
            _progress += dt * Math.Clamp(skill / MathF.Max(.5f, resistance), .3f, 2f);
            // Small slot differences keep the whole front from shedding on the same frame.
            if (_progress >= 1.1f + (int)defender.Slot % 4 * .12f)
            { _winRemaining = 1.25f; _progress = 0; }
        }
        else _progress = MathF.Max(0, _progress - dt * .75f);
        _contacts = 0; _resistance = 0;
    }

    internal void Contact(float protectionStrength)
    {
        _contacts++;
        _resistance = MathF.Max(_resistance, protectionStrength);
    }
}
