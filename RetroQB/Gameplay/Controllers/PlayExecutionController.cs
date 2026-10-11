using System.Linq;
using System.Numerics;
using RetroQB.AI;
using RetroQB.Core;
using RetroQB.Entities;
using RetroQB.Input;
using RetroQB.Gameplay.Defense;

namespace RetroQB.Gameplay.Controllers;

/// <summary>
/// Coordinates the active play execution: QB, receivers, defenders, blockers.
/// Delegates receiver-specific logic to <see cref="ReceiverUpdateController"/>.
/// </summary>
public sealed class PlayExecutionController
{
    private readonly IPlayerMovementInput _input;
    private readonly ReceiverUpdateController _receiverController;
    public BackfieldController Backfield { get; } = new();
    public DesignedOffenseController Design { get; } = new();
    public PossessionControl Possession { get; } = new();
    public SprintBurst OffenseSprint { get; } = new();
    public SprintBurst DefenseSprint { get; } = new();
    private Vector2 _lastInput;
    private float _passReadyRemaining;
    public ControlContext Control { get; set; } = new();
    public OffensiveIntent? CpuIntent { get; set; }
    public DefensiveRuntime? DefenseRuntime { get; set; }
    public bool ScreenRelativeDefensiveInput { get; set; }
    public string ExchangeStatus => !Backfield.AllowsThrow ? "FAKE" : _passReadyRemaining > 0 ? "PASS READY" : "";
    public void Reset()
    {
        Backfield.Reset();
        Design.Reset();
        Possession.Reset();
        OffenseSprint.Reset();
        DefenseSprint.Reset();
        _lastInput = Vector2.Zero;
        _passReadyRemaining = 0;
    }
    public void ObservePossession(Ball ball, PlayManager play) => Possession.Observe(ball, play.SelectedPlay, _lastInput);

    public PlayExecutionController(IPlayerMovementInput input, BlockingController blockingController)
    {
        _input = input;
        _receiverController = new ReceiverUpdateController(blockingController);
    }

    /// <summary>
    /// Updates all entities during an active play.
    /// </summary>
    public void UpdatePlay(
        Quarterback qb,
        Ball ball,
        IReadOnlyList<Receiver> receivers,
        IReadOnlyList<Defender> defenders,
        IReadOnlyList<Blocker> blockers,
        PlayManager playManager,
        bool qbPastLos,
        bool usesZoneResponsibilities,
        bool isUnderneathManCoverage,
        Action<Entity> clampToField,
        float dt)
    {
        if (DefenseRuntime != null && dt == 0) return;
        var decision = DefenseRuntime?.Decide(DefensiveSighting.Capture(qb, ball, receivers, defenders, blockers), dt,
            human: Control.ControlledDefender(defenders)?.Slot, speedMultiplier: playManager.DefenderSpeedMultiplier);
        if (DefenseRuntime?.Stopped == true) return;
        if (decision != null)
        {
            foreach (var defender in defenders)
            {
                var defensiveIntent = decision.Decisions.Single(i => i.Actor == defender.Slot);
                defender.IsRusher = defensiveIntent.ActiveRusher;
                defender.CoverageReceiverIndex = defensiveIntent.Primary?.Value ?? -1;
                if (defender != Control.ControlledDefender(defenders))
                    defender.Velocity = DefenderMotor.Velocity(decision.Observation.Visible.Defenders.Single(d => d.Id == defender.Slot),
                        defensiveIntent, decision.Observation.Visible.Defenders, playManager.DefenderSpeedMultiplier, dt);
            }
        }
        Vector2 humanInput = _input.GetMovementDirection();
        humanInput = Constants.OrientDirection(humanInput, ScreenRelativeDefensiveInput && Control.HumanOnDefense);
        OffensiveIntent intent = Control.HumanOnDefense ? CpuIntent ?? new(Vector2.Zero)
            : new(humanInput, _input.IsSprintHeld());
        Vector2 inputDir = intent.Movement;
        Possession.Tick(dt);
        Possession.Observe(ball, playManager.SelectedPlay, _lastInput);
        _lastInput = inputDir;
        _passReadyRemaining = MathF.Max(0, _passReadyRemaining - dt);
        bool wasLocked = !Backfield.AllowsThrow;
        Backfield.Update(playManager.SelectedPlay, ball, qb, receivers, dt,
            cancelPlayAction: !Control.HumanOnDefense && inputDir.LengthSquared() > 0.001f);
        if (wasLocked && Backfield.AllowsThrow) _passReadyRemaining = .6f;
        Design.Update(playManager.SelectedPlay, ball, qb, Backfield,
            !Control.HumanOnDefense && inputDir.LengthSquared() > .001f,
            Control.HumanOnDefense && intent.Sprint, dt, playManager.LineOfScrimmage);
        Receiver? controlledReceiver = ball.State == BallState.HeldByReceiver ? ball.Holder as Receiver : null;

        // Reset per-frame blocking contact state before any blocker logic runs
        BlockingUtils.ResetDefenderBlockingState(defenders, dt);
        var manual = Control.ControlledDefender(defenders);
        float defensiveSprint = DefenseSprint.Update(manual != null && _input.IsSprintHeld(),
            humanInput.LengthSquared() > .001f, dt);
        if (manual != null)
            manual.Velocity = (humanInput.LengthSquared() > 1 ? Vector2.Normalize(humanInput) : humanInput)
                * manual.Speed * playManager.DefenderSpeedMultiplier * (1f + .15f * defensiveSprint);

        // Update QB
        Vector2 qbInput = ball.State == BallState.HeldByQB
            ? Design.QuarterbackMovement(qb.Position, playManager.LineOfScrimmage, qb.TeamAttributes.GetQbMaxSpeed(), dt) ?? inputDir : inputDir;
        Vector2 receiverInput = controlledReceiver == null || Control.HumanOnDefense ? inputDir : Possession.Resolve(inputDir);
        bool movingCarrier = ball.State == BallState.HeldByQB ? qbInput.LengthSquared() > .001f
            : controlledReceiver != null && receiverInput.LengthSquared() > .001f;
        // One offensive budget survives catches and handoffs for both input sources.
        float sprint = OffenseSprint.Update(intent.Sprint, movingCarrier, dt);
        UpdateQuarterback(qb, ball, defenders, qbInput, sprint, dt, clampToField);

        // Update receivers
        _receiverController.UpdateAll(receivers, qb, ball, defenders, controlledReceiver,
            receiverInput, sprint > 0,
            qbPastLos, isUnderneathManCoverage, playManager, dt, clampToField, Backfield, blockers,
            Control.HumanOnDefense || Possession.SuppressTurnBoost, Design, sprint);
        Backfield.TryHandoff(playManager.SelectedPlay, ball, qb, receivers);
        ObservePossession(ball, playManager);

        // Update defenders
        if (DefenseRuntime == null)
            UpdateDefenders(defenders, qb, receivers, ball, playManager, qbPastLos, usesZoneResponsibilities, clampToField, dt);

        // Update blockers
        UpdateBlockers(blockers, defenders, qb, ball, playManager, clampToField, dt);
        // All block contacts can slow/displace the human defender before its single integration.
        if (DefenseRuntime != null)
        {
            foreach (var defender in defenders) { defender.Update(dt); clampToField(defender); }
        }
        else if (manual != null) { manual.Update(dt); clampToField(manual); }
    }

    private void UpdateQuarterback(
        Quarterback qb,
        Ball ball,
        IReadOnlyList<Defender> defenders,
        Vector2 inputDir,
        float sprint,
        float dt,
        Action<Entity> clampToField)
    {
        if (ball.State == BallState.HeldByQB)
        {
            qb.ApplyInput(inputDir, sprint > 0, false, dt, sprint);
            if (Control.HumanOnDefense && CpuIntent?.PocketMovement == true && Design.PocketPhase is not (PocketPhase.Moving or PocketPhase.Holding) && qb.Velocity.Length() > 3.2f)
                qb.Velocity = Vector2.Normalize(qb.Velocity) * 3.2f;
        }
        else if (ball.State == BallState.HeldByReceiver)
        {
            ApplyQuarterbackSupport(qb, ball, defenders, dt, clampToField);
        }
        else
        {
            qb.ApplyInput(Vector2.Zero, false, false, dt);
        }
        qb.Update(dt);
        clampToField(qb);
    }

    private static void ApplyQuarterbackSupport(
        Quarterback qb,
        Ball ball,
        IReadOnlyList<Defender> defenders,
        float dt,
        Action<Entity> clampToField)
    {
        qb.ApplyInput(Vector2.Zero, false, false, dt);

        if (ball.Holder is not Receiver ballCarrier)
        {
            return;
        }

        const float supportRadius = 6.0f;
        const float defenderThreatRadius = 5.0f;
        const float qbAssistReach = 3.5f;
        const float engageBuffer = 0.9f;
        const float qbBlockStrength = 0.8f;
        const float qbBlockSlow = 0.16f;

        if (Vector2.DistanceSquared(qb.Position, ballCarrier.Position) > supportRadius * supportRadius)
        {
            return;
        }

        Defender? target = GetClosestThreatToBallCarrier(defenders, qb.Position, ballCarrier.Position, defenderThreatRadius, qbAssistReach);
        if (target == null)
        {
            return;
        }

        Vector2 toTarget = target.Position - qb.Position;
        if (toTarget.LengthSquared() > 0.001f)
        {
            qb.ApplyInput(Vector2.Normalize(toTarget), false, false, dt);
        }

        float contactRange = qb.Radius + target.Radius + engageBuffer;
        float distance = Vector2.Distance(qb.Position, target.Position);
        if (distance > contactRange)
        {
            return;
        }

        BlockingUtils.RegisterBlockContact(target);

        Vector2 pushDir = BlockingUtils.SafeNormalize(target.Position - qb.Position);
        float overlap = contactRange - distance;
        float shedBoost = BlockingUtils.GetTackleShedBoost(target.Position, ballCarrier.Position);
        float holdStrength = Constants.BlockHoldStrength * qbBlockStrength * (1f - (0.55f * shedBoost));
        float overlapBoost = 5.5f * (1f - (0.55f * shedBoost));

        target.Position += pushDir * (holdStrength + overlap * overlapBoost) * dt;
        target.Velocity *= BlockingUtils.GetDefenderSlowdown(qbBlockStrength, qbBlockSlow);
        qb.Velocity *= 0.22f;
        clampToField(target);
    }

    private void UpdateDefenders(
        IReadOnlyList<Defender> defenders,
        Quarterback qb,
        IReadOnlyList<Receiver> receivers,
        Ball ball,
        PlayManager playManager,
        bool qbPastLos,
        bool usesZoneResponsibilities,
        Action<Entity> clampToField,
        float dt)
    {
        bool isRunPlayWithRb = BlockingUtils.IsRunPlayActiveWithRunningBack(playManager.SelectedPlayType, ball);
        float runDefenseAdjust = isRunPlayWithRb ? 0.9f : 1f;

        foreach (var defender in defenders)
        {
            if (defender == Control.ControlledDefender(defenders)) continue;
            float speedMultiplier = playManager.DefenderSpeedMultiplier * runDefenseAdjust;
            DefenderTargeting.UpdateDefender(
                defender,
                qb,
                receivers,
                ball,
                speedMultiplier,
                dt,
                qbPastLos,
                isRunPlayWithRb,
                usesZoneResponsibilities,
                playManager.LineOfScrimmage);
            clampToField(defender);
        }
    }

    private void UpdateBlockers(
        IReadOnlyList<Blocker> blockers,
        IReadOnlyList<Defender> defenders,
        Quarterback qb,
        Ball ball,
        PlayManager playManager,
        Action<Entity> clampToField,
        float dt)
    {
        bool runBlockingBoost = BlockingUtils.IsRunPlayActiveWithRunningBack(playManager.SelectedPlayType, ball);
        Vector2? ballCarrierPosition = BlockingUtils.GetBallCarrierPosition(ball, qb);

        OffensiveLinemanAI.UpdateBlockers(
            blockers.ToList(),
            defenders.ToList(),
            playManager.SelectedPlay,
            playManager.LineOfScrimmage,
            dt,
            runBlockingBoost,
            clampToField,
                    ballCarrierPosition, qb.Position, Backfield.OpeningComplete, _receiverController.ProtectionAssignments,
                    Design, ball);
    }

    /// <summary>
    /// Attempts to handoff to the running back on run plays.
    /// </summary>
    public void TryHandoffToRunningBack(
        PlayManager playManager,
        Ball ball,
        Quarterback qb,
        IReadOnlyList<Receiver> receivers)
    {
        Backfield.TryHandoff(playManager.SelectedPlay, ball, qb, receivers);
        ObservePossession(ball, playManager);
    }

    private static Defender? GetClosestThreatToBallCarrier(
        IReadOnlyList<Defender> defenders,
        Vector2 qbPosition,
        Vector2 ballCarrierPosition,
        float maxDistance,
        float maxQbDistance)
    {
        Defender? closest = null;
        float bestDistanceSq = maxDistance * maxDistance;
        float maxQbDistanceSq = maxQbDistance * maxQbDistance;

        foreach (var defender in defenders)
        {
            float distanceSq = Vector2.DistanceSquared(defender.Position, ballCarrierPosition);
            if (distanceSq >= bestDistanceSq)
            {
                continue;
            }

            if (Vector2.DistanceSquared(defender.Position, qbPosition) > maxQbDistanceSq)
            {
                continue;
            }

            bestDistanceSq = distanceSq;
            closest = defender;
        }

        return closest;
    }

}
