using System.Numerics;

namespace RetroQB.Gameplay;

public enum SpecialTeamsPhase { Setup, Snap, Flight, Return, Result }
public sealed class SpecialTeamsPlayer(Vector2 position, string role)
{
    public Vector2 Position = position;
    public Vector2 Velocity;
    public string Role { get; } = role;
}
public sealed record KickReturnResult(float ReceivingYard, bool Touchback, bool Touchdown, int ReturnYards, bool Safety = false, bool Blocked = false);

/// <summary>Playable punt/kickoff flight, coverage, blocking and return in kicking-team coordinates.</summary>
public sealed class SpecialTeamsPlay
{
    private static readonly float[] KickoffCoverageLanes = [-18f, -14f, -10f, -6f, -2f, 2f, 6f, 10f, 14f, 18f, 0f];
    private static readonly float[] PuntCoverageLanes = [-20f, -15f, -10f, -6f, -2f, 2f, 6f, 10f, 15f, 20f, 0f];
    public bool IsKickoff { get; }
    public SpecialTeamsPhase Phase { get; private set; }
    public List<SpecialTeamsPlayer> Coverage { get; } = new();
    public List<SpecialTeamsPlayer> Blockers { get; } = new();
    public SpecialTeamsPlayer Returner { get; }
    public SpecialTeamsPlayer Kicker { get; }
    public KickDefenseCall? DefenseCall { get; private set; }
    public KickBlockRush? BlockRush { get; private set; }
    public float ReturnLaneX => GetReturnLaneX(DefenseCall);
    internal float GetReturnLaneX(KickDefenseCall? call)
        => Math.Clamp(_landing.X + (call == KickDefenseCall.ReturnLeft ? -12 : 12), 4, Constants.FieldWidth - 4);
    /// <summary>Index into the coverage unit, with the kicker at the end.</summary>
    public int ControlledCoverageIndex { get; private set; } = 3;
    public SpecialTeamsPlayer ControlledCoveragePlayer => _coveragePlayers[ControlledCoverageIndex];
    public Vector2 BallPosition { get; private set; }
    public float BallHeight { get; private set; }
    public float LineOfScrimmage { get; }
    public KickReturnResult? Result { get; private set; }
    public float Seconds { get; private set; }
    public SprintBurst ReturnSprint { get; } = new();
    public SprintBurst CoverageSprint { get; } = new();
    private float _phaseSeconds;
    private readonly Vector2 _launch, _landing;
    private float _catchY;
    private readonly SpecialTeamsPlayer[] _blockingPlayers;
    private readonly SpecialTeamsPlayer[] _coveragePlayers;
    private readonly Dictionary<SpecialTeamsPlayer, SpecialTeamsPlayer> _returnAssignments = new();
    private readonly Dictionary<SpecialTeamsPlayer, float> _contactStarted = new();
    private float _nextAssignment;
    private int ReturnSide => DefenseCall == KickDefenseCall.ReturnLeft ? -1 : 1;
    private bool HasReturnScheme => DefenseCall is KickDefenseCall.ReturnLeft or KickDefenseCall.ReturnRight;
    public SpecialTeamsPlay(bool kickoff, float ownYard, Random random)
    {
        IsKickoff = kickoff; LineOfScrimmage = ownYard + 10;
        float center = Constants.FieldWidth / 2;
        _launch = new(center, kickoff ? LineOfScrimmage : Math.Max(1, LineOfScrimmage - 14));
        float landingX = 10 + (float)random.NextDouble() * 33;
        // Explicit one-in-seven touchback chance, independent of kick placement.
        bool touchback = kickoff && random.Next(7) == 0;
        float landingY = kickoff
            ? (touchback ? 110 : 90) + (float)random.NextDouble() * (touchback ? 3 : 15)
            : Math.Min(118, LineOfScrimmage + 36 + (float)random.NextDouble() * 14);
        _landing = new(landingX, landingY);
        Kicker = new(_launch - new Vector2(0, kickoff ? 3 : 0), kickoff ? "K" : "P");
        BallPosition = kickoff ? _launch : new(center, LineOfScrimmage);
        for (int i = 0; i < 10; i++)
        {
            // Punt: seven on the line (including two wide gunners), three protectors, and the punter.
            float x = kickoff ? 3 + i * (Constants.FieldWidth - 6) / 9
                : i >= 7 ? center + (i - 8) * 4
                : i is 0 or 6 ? 4 + i * 7.5f : center + (i - 3) * 2.6f;
            float y = LineOfScrimmage - (kickoff ? 1 : i >= 7 ? i == 8 ? 8 : 5 : 0);
            Coverage.Add(new(new(x, y), i == 3 ? "LB" : "ST"));
        }
        Returner = new(new(_landing.X, Math.Min(108, _landing.Y)), "KR");
        for (int i = 0; i < 10; i++)
        {
            float y = kickoff ? (i < 5 ? LineOfScrimmage + 12 : Returner.Position.Y - 14)
                : i < 7 ? LineOfScrimmage + 3 : Math.Max(LineOfScrimmage + 8, Returner.Position.Y - 13);
            float x = kickoff ? 8 + i % 5 * 9
                : i < 5 ? center + (i - 2) * 3
                : i < 7 ? 4 + (i - 5) * 45 : center + (i - 8) * 10;
            Blockers.Add(new(new(x, y), "BL"));
        }
        _coveragePlayers = Coverage.Append(Kicker).ToArray();
        _blockingPlayers = _coveragePlayers.Concat(Blockers).ToArray();
    }
    public void Start()
    {
        if (Phase != SpecialTeamsPhase.Setup) return;
        Phase = SpecialTeamsPhase.Snap; _phaseSeconds = 0;
        if (DefenseCall == KickDefenseCall.PuntBlock)
            BlockRush = new(Blockers[0].Position, _launch, .95f);
    }

    public void SelectDefense(KickDefenseCall call)
    {
        if (Phase != SpecialTeamsPhase.Setup || call is KickDefenseCall.FieldGoalBlock or KickDefenseCall.SafeRush
            || IsKickoff && call == KickDefenseCall.PuntBlock) return;
        DefenseCall = call;
    }

    internal void SwitchCoveragePlayer()
    {
        if (Phase is not (SpecialTeamsPhase.Flight or SpecialTeamsPhase.Return)) return;
        int closest = ControlledCoverageIndex;
        float closestDistance = float.PositiveInfinity;
        for (int i = 0; i < _coveragePlayers.Length; i++)
        {
            if (i == ControlledCoverageIndex) continue;
            float distance = Vector2.DistanceSquared(_coveragePlayers[i].Position, BallPosition);
            if (distance >= closestDistance) continue;
            closest = i;
            closestDistance = distance;
        }
        ControlledCoverageIndex = closest;
    }

    public void Update(float dt, Vector2 movement, bool sprint, bool userReceiving, bool jump = false)
    {
        if (!float.IsFinite(dt) || dt < 0) throw new ArgumentOutOfRangeException(nameof(dt));
        // Small steps prevent players tunneling through a block during a slow frame.
        while (dt > 0 && Phase is not (SpecialTeamsPhase.Setup or SpecialTeamsPhase.Result))
        {
            float step = Math.Min(dt, 1f / 120);
            UpdateStep(step, movement, sprint, userReceiving, jump);
            jump = false;
            dt -= step;
        }
    }
    private void UpdateStep(float dt, Vector2 movement, bool sprint, bool userReceiving, bool jump)
    {
        if (Phase is SpecialTeamsPhase.Setup or SpecialTeamsPhase.Result) return;
        Seconds += dt; _phaseSeconds += dt;
        if (movement.LengthSquared() > 1) movement = Vector2.Normalize(movement);
        if (Phase == SpecialTeamsPhase.Snap)
        {
            float duration = IsKickoff ? .65f : BlockRush != null ? .95f : .55f;
            if (BlockRush is { } rush)
            {
                bool blocked = rush.Update(dt, jump && userReceiving);
                Blockers[0].Position = rush.Position;
                if (blocked)
                {
                    BallPosition = _launch;
                    Result = new(Math.Clamp(110 - _launch.Y, 1, 99), false, false, 0, Blocked: true);
                    Phase = SpecialTeamsPhase.Result;
                    return;
                }
            }
            if (IsKickoff) Kicker.Position = Vector2.Lerp(_launch - new Vector2(0, 3), _launch, Math.Min(1, _phaseSeconds / duration));
            else BallPosition = Vector2.Lerp(new(Constants.FieldWidth / 2, LineOfScrimmage), _launch, Math.Min(1, _phaseSeconds / duration));
            if (_phaseSeconds >= duration) { Phase = SpecialTeamsPhase.Flight; _phaseSeconds = 0; BallPosition = _launch; }
            return;
        }
        if (Phase == SpecialTeamsPhase.Flight)
        {
            float progress = Math.Min(1, _phaseSeconds / (IsKickoff ? 3.1f : 2.6f));
            BallPosition = Vector2.Lerp(_launch, _landing, progress); BallHeight = 5 * MathF.Sin(progress * MathF.PI);
            MoveCoverage(dt, userReceiving, movement, sprint);
            if (progress >= 1)
            {
                BallHeight = 0;
                if (_landing.Y >= 110) { Finish(20, true); return; }
                Returner.Position = _landing; _catchY = _landing.Y;
                Phase = SpecialTeamsPhase.Return; _phaseSeconds = 0;
                _contactStarted.Clear();
                _nextAssignment = 0;
            }
            return;
        }
        Vector2 direction = movement;
        if (!userReceiving)
        {
            var nearest = _coveragePlayers.MinBy(p => Vector2.DistanceSquared(p.Position, Returner.Position))!;
            float evade = Vector2.Distance(nearest.Position, Returner.Position) < 10 ? MathF.Sign(Returner.Position.X - nearest.Position.X) : 0;
            if (Returner.Position.X < 5) evade = 1;
            if (Returner.Position.X > Constants.FieldWidth - 5) evade = -1;
            direction = Vector2.Normalize(new Vector2(evade * .7f, -1));
        }
        float turbo = ReturnSprint.Update(!userReceiving || sprint, direction.LengthSquared() > .001f, dt);
        Returner.Velocity = direction * (7.3f + 1.7f * turbo);
        Returner.Position += Returner.Velocity * dt; BallPosition = Returner.Position;
        if (Returner.Position.Y <= 10) { Finish(100, false, true); return; }
        if (Returner.Position.Y >= 110) { Finish(0, safety: true); return; }
        if (Returner.Position.X <= 0 || Returner.Position.X >= Constants.FieldWidth)
        { Finish(Math.Clamp(110 - Returner.Position.Y, 1, 99)); return; }
        MoveCoverage(dt, userReceiving, movement, sprint);
        if (_coveragePlayers.Any(p => !IsSealed(p) && Vector2.DistanceSquared(p.Position, Returner.Position) < 2.25f))
            Finish(Math.Clamp(110 - Returner.Position.Y, 1, 99));
    }
    private void MoveCoverage(float dt, bool userReceiving, Vector2 movement, bool sprint)
    {
        float turbo = CoverageSprint.Update(!userReceiving && sprint, movement.LengthSquared() > .001f, dt);
        if (HasReturnScheme && Seconds >= _nextAssignment) AssignReturnBlocks();
        for (int i = 0; i < Blockers.Count; i++)
        {
            var blocker = Blockers[i];
            var threat = HasReturnScheme ? _returnAssignments.GetValueOrDefault(blocker)
                : _coveragePlayers.MinBy(p => Vector2.DistanceSquared(p.Position, blocker.Position));
            // Approach from the lane side, then drive the pursuer away from it.
            Vector2 target = threat == null ? new(ReturnLaneX - ReturnSide * 5, Returner.Position.Y - 7)
                : HasReturnScheme ? ReturnBlockLandmark(threat, ReturnSide) : threat.Position;
            blocker.Velocity = Toward(blocker.Position, target) * (HasReturnScheme ? 6.6f : 5.4f);
            blocker.Position += blocker.Velocity * dt;
            if (HasReturnScheme && threat != null && HasLeverage(blocker, threat))
                _contactStarted.TryAdd(threat, Seconds);
        }
        // Once the ball is kicked, the kicker/punter joins the same coverage and contact rules.
        for (int i = 0; i < _coveragePlayers.Length; i++)
        {
            var player = _coveragePlayers[i];
            var controlledByUser = !userReceiving && i == ControlledCoverageIndex;
            float speed = 7.1f + (controlledByUser ? 1.9f * turbo : 0);
            // Return-team blocks delay coverage, but should not stop a lane
            // player from working around contact on kickoffs or punts.
            if (Blockers.Any(b => Vector2.DistanceSquared(b.Position, player.Position) < 5)) speed *= .62f;
            var direction = controlledByUser ? movement : Toward(player.Position, GetCoverageTarget(i, speed));
            player.Velocity = direction * speed;
            if (IsSealed(player)) player.Velocity = new(-ReturnSide * 2.8f, player.Velocity.Y * .12f);
            player.Position += player.Velocity * dt;
            player.Position = new(Math.Clamp(player.Position.X, 0, Constants.FieldWidth), Math.Clamp(player.Position.Y, 1, 119));
        }
        var players = _blockingPlayers;
        for (int iteration = 0; iteration < 6; iteration++)
        for (int i = 0; i < players.Length; i++)
        for (int j = i + 1; j < players.Length; j++)
        {
            var a = players[i]; var b = players[j];
            var delta = b.Position - a.Position;
            float distance = delta.Length();
            const float separation = 1.8f;
            if (distance >= separation) continue;
            var normal = distance > .001f ? delta / distance : Vector2.UnitX;
            var correction = normal * ((separation - distance) / 2);
            a.Position -= correction; b.Position += correction;
            // Cancel inward motion; players can still slide around a block.
            float closing = Vector2.Dot(b.Velocity - a.Velocity, normal);
            if (closing < 0) { a.Velocity += normal * closing / 2; b.Velocity -= normal * closing / 2; }
        }
    }

    private void AssignReturnBlocks()
    {
        _nextAssignment = Seconds + .2f;
        // Keep existing contact while other blockers pick up distinct threats to the return lane.
        foreach (var pair in _returnAssignments.ToArray())
            if (!HasLeverage(pair.Key, pair.Value) || !IsSealed(pair.Value)) _returnAssignments.Remove(pair.Key);
        var available = Blockers.Where(blocker => !_returnAssignments.ContainsKey(blocker)).ToList();
        float lane = Phase == SpecialTeamsPhase.Return
            ? Math.Clamp(ReturnLaneX, Returner.Position.X - 8, Returner.Position.X + 8) : ReturnLaneX;
        foreach (var (blocker, threat) in PlanReturnBlocks(lane, ReturnSide, available,
            _coveragePlayers.Where(player => !_returnAssignments.ContainsValue(player)).ToArray()))
            _returnAssignments.Add(blocker, threat);
    }

    internal IEnumerable<(SpecialTeamsPlayer Blocker, Vector2 Landmark)> PreviewReturnBlocks(KickDefenseCall call)
    {
        int side = call == KickDefenseCall.ReturnLeft ? -1 : 1;
        return PlanReturnBlocks(GetReturnLaneX(call), side, Blockers.ToList(), _coveragePlayers)
            .Select(pair => (pair.Blocker, ReturnBlockLandmark(pair.Threat, side)));
    }

    private static Vector2 ReturnBlockLandmark(SpecialTeamsPlayer threat, int side)
        => threat.Position + new Vector2(side * 1.2f, .65f);

    private IEnumerable<(SpecialTeamsPlayer Blocker, SpecialTeamsPlayer Threat)> PlanReturnBlocks(
        float lane, int side, List<SpecialTeamsPlayer> available, IEnumerable<SpecialTeamsPlayer> threats)
    {
        foreach (var threat in threats
            .OrderBy(player => Math.Abs(player.Position.X - lane) + Math.Abs(player.Position.Y - Returner.Position.Y) * .65f))
        {
            if (available.Count == 0) yield break;
            var leverage = ReturnBlockLandmark(threat, side);
            var blocker = available.MinBy(player => Vector2.DistanceSquared(player.Position, leverage))!;
            available.Remove(blocker);
            yield return (blocker, threat);
        }
    }

    private bool HasLeverage(SpecialTeamsPlayer blocker, SpecialTeamsPlayer threat)
        => Vector2.DistanceSquared(blocker.Position, threat.Position) <= 5.3f
            && (blocker.Position.X - threat.Position.X) * ReturnSide >= -.3f;

    private bool IsSealed(SpecialTeamsPlayer threat)
        => _contactStarted.TryGetValue(threat, out float start) && Seconds - start < 1.35f
            && _returnAssignments.Any(pair => ReferenceEquals(pair.Value, threat) && HasLeverage(pair.Key, threat));

    internal IEnumerable<SpecialTeamsPlayer> ActiveReturnBlocks => _coveragePlayers.Where(IsSealed);
    internal IEnumerable<KeyValuePair<SpecialTeamsPlayer, SpecialTeamsPlayer>> EngagedReturnBlockPairs
        => _returnAssignments.Where(pair => IsSealed(pair.Value));

    private Vector2 GetCoverageTarget(int index, float speed)
    {
        if (Phase == SpecialTeamsPhase.Flight)
        {
            // Keep coverage lanes while the kick is in flight.
            float offset = (IsKickoff ? KickoffCoverageLanes : PuntCoverageLanes)[index];
            float spread = IsKickoff ? 0.55f : 0.42f;
            return new(Math.Clamp(_landing.X + offset * spread, 2f, Constants.FieldWidth - 2f),
                Math.Max(1f, _landing.Y - 3f));
        }

        // After the catch, every AI defender closes on the carrier. A landmark
        // moving ahead of him can otherwise keep a defender in a parallel lane
        // forever. Recompute the intercept so cuts and missed tackles get a response.
        var player = _coveragePlayers[index];
        for (float seconds = 0; seconds <= 1.5f; seconds += .1f)
        {
            Vector2 intercept = Returner.Position + Returner.Velocity * seconds;
            if (Vector2.Distance(player.Position, intercept) <= speed * seconds + 1.5f)
                return intercept;
        }
        // An unreachable carrier still gets pursuit at actual speed, with only
        // a short lead rather than an ever-retreating contain landmark.
        float leadSeconds = MathF.Min(.35f, Vector2.Distance(player.Position, Returner.Position) / speed);
        return Returner.Position + Returner.Velocity * leadSeconds;
    }
    private static Vector2 Toward(Vector2 from, Vector2 to)
        => Vector2.DistanceSquared(from, to) < .01f ? Vector2.Zero : Vector2.Normalize(to - from);
    private void Finish(float yard, bool touchback = false, bool touchdown = false, bool safety = false)
    {
        Result = new(yard, touchback, touchdown, touchback ? 0 : (int)MathF.Round(_catchY - Returner.Position.Y), safety);
        Phase = SpecialTeamsPhase.Result; Returner.Velocity = Vector2.Zero;
    }
}
