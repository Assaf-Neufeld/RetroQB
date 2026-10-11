using System.Numerics;
using System.Reflection;
using System.Text.Json;
using RetroQB.Data;
using RetroQB.Entities;
using RetroQB.Gameplay;
using RetroQB.Gameplay.Defense;
using RetroQB.Input;

// Public gameplay fixtures also run against an archived RetroQB.dll for a like-for-like baseline.
string output = Path.GetFullPath(args.FirstOrDefault() ?? "artifacts/defense-balance/paired.json");
var rows = new List<object>();
int failures = 0;
string[] plays = ["pass.mesh", "pass.four-verts", "pass.pistol-twins.scissors", "pass.bunch-quick",
    "pass.gun-doubles.pa-cross", "pass.pistol-twins.bootleg"];
foreach (bool humanOffense in new[] { true, false })
foreach (string call in plays)
foreach (string defense in new[] { "def.cover1", "def.cover2-man", "def.cover3", "def.quarters-match.v2" })
foreach (int seed in new[] { 101, 202, 303, 404, 505, 606 })
{
    var input = new PreviewInput();
    var offense = TeamCatalog.Get("ballers"); var opponent = TeamCatalog.Get("crimson-rush");
    var match = humanOffense ? new TimedMatch(offense, opponent, offense.Id, start: new(50))
        : new TimedMatch(opponent, offense, offense.Id, start: new(50));
    var drive = new DefensiveDrive(input, seed, fixedCall: call, match: match, engine: DefensiveEngineMode.Production);
    // These development hooks are internal to the production assembly; reflection keeps this harness
    // compatible with the saved baseline, without exposing controls in the game.
    bool selected = humanOffense
        ? (bool)typeof(DefensiveDrive).GetMethod("SelectCompiledDefenseForDevelopment", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(drive, [defense])!
        : drive.SelectDefense(defense);
    if (!selected) throw new InvalidOperationException($"Rejected {defense}");
    if (!humanOffense)
    {
        var control = new ControlContext(true);
        typeof(ControlContext).GetProperty("AutomateDefense", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(control, true);
        drive.Execution.Control = control;
    }
    if (!drive.Snap()) throw new InvalidOperationException("Snap rejected.");
    float? releaseSeconds = null, releasePressureDistance = null;
    int pocketFrames = 0, pressuredFrames = 0;
    for (int frame = 0; drive.Live && frame < 60 * 30; frame++)
    {
        int? target = null;
        var read = drive.Plays.SelectedPlay.Reads.FirstOrDefault();
        if (humanOffense && read != null && drive.LiveSeconds >= MathF.Max(1.3f, read.EarliestSeconds)
            && drive.Actors.Receivers.Single(r => r.Slot == read.Slot).RouteState.StepIndex >= read.AfterStep)
            target = drive.Actors.Receivers.Where(r => r.Eligible).OrderBy(r => r.Slot.GetPriorityOrder())
                .Select(r => r.Slot).ToList().IndexOf(read.Slot);
        input.ThrowTarget = target;
        input.Movement = humanOffense && drive.Actors.Ball.State == BallState.HeldByReceiver ? Vector2.UnitY : Vector2.Zero;
        bool held = drive.Actors.Ball.State == BallState.HeldByQB;
        if (held)
        {
            pocketFrames++;
            if (drive.Actors.Defenders.Any(d => d.IsRusher && !d.IsBeingBlocked
                && Vector2.Distance(d.Position, drive.Actors.Qb.Position) < 6)) pressuredFrames++;
        }
        drive.Update(1f / 60);
        if (held && drive.Actors.Ball.State == BallState.InAir)
        {
            releaseSeconds = drive.LiveSeconds;
            releasePressureDistance = drive.Actors.Defenders.Where(d => d.PositionRole is DefensivePosition.DL or DefensivePosition.DE)
                .Min(d => Vector2.Distance(d.Position, drive.Actors.Qb.Position));
        }
    }
    var result = drive.LastResult;
    if (drive.Live || result == null) failures++;
    rows.Add(new { HumanOffense = humanOffense, Call = call, Defense = defense, Seed = seed,
        Failure = drive.Live || result == null ? "No terminal event" : null, ReleaseSeconds = releaseSeconds,
        ReleasePressureDistance = releasePressureDistance, PocketFrames = pocketFrames, PressuredFrames = pressuredFrames,
        Reason = result?.Event.Reason.ToString(), Attempt = result?.Event.Stats?.PassAttempt ?? false,
        Completion = result?.Event.Stats?.Completion ?? false, Gain = result?.Gain ?? 0 });
    if (rows.Count % 48 == 0) Console.WriteLine($"Paired passing: {rows.Count} plays");
}
Directory.CreateDirectory(Path.GetDirectoryName(output)!);
File.WriteAllText(output, JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Saved {rows.Count} plays to {output}; {failures} failures");
Environment.ExitCode = failures == 0 ? 0 : 1;

sealed class PreviewInput : IGameInput
{
    public int? ThrowTarget { get; set; }
    public Vector2 Movement { get; set; }
    public int? GetThrowTarget() => ThrowTarget;
    public Vector2 GetMovementDirection() => Movement;
    public bool IsSprintHeld() => false;
}
