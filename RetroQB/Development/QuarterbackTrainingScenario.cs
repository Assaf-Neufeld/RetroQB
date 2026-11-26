using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using RetroQB.AI;
using RetroQB.Gameplay;
using RetroQB.Gameplay.Defense;

namespace RetroQB.Development;

internal static class QuarterbackTrainingScenario
{
    internal static int Run(ScenarioLaunchOptions options)
    {
        string directory = Path.GetFullPath(options.OutputDirectory ?? "artifacts/decision-model/outcomes");
        Directory.CreateDirectory(directory);
        string logPath = Path.Combine(directory, $"decisions-{Guid.NewGuid():N}.jsonl");
        using var log = new QuarterbackTrainingLog(logPath, 4096);
        QuarterbackTransformer model = QuarterbackTransformer.Shared;
        string? modelPath = Environment.GetEnvironmentVariable("RETROQB_TRAINING_MODEL");
        if (!string.IsNullOrWhiteSpace(modelPath))
        {
            using var stream = File.OpenRead(modelPath);
            model = new QuarterbackTransformer(stream);
        }
        // Warm tiered compilation before measuring decisions.
        for (int i = 0; i < 200; i++) model.Evaluate([0, 1, 18, 51, 52, 70, 72, 73, 75, 92]);
        var samples = new List<object>();
        int failures = 0, attempts = 0, completions = 0, interceptions = 0, sacks = 0, conversions = 0;
        double gain = 0;
        var clock = Stopwatch.StartNew();
        foreach (int seed in Enumerable.Range(options.Seed, 6))
        foreach (string team in new[] { "scarlet-guard", "crimson-rush", "bloodline-bastion" })
        foreach (var start in new[] { new DriveStart(20), new DriveStart(50, 3, 8), new DriveStart(88, 3, 2) })
        foreach (var play in PlaybookBuilder.BuildCatalog().Plays.Where(p => p.Family == PlayType.Pass))
        {
            var user = TeamCatalog.Get("ballers");
            var cpu = TeamCatalog.Get(team);
            var input = new ScriptedInput();
            var drive = new DefensiveDrive(input, seed, fixedCall: play.Id,
                match: new(user, cpu, cpu.Id, start: start), engine: DefensiveEngineMode.Production);
            drive.EnableDecisionTraining(log, $"sim-{seed}-{team}-{start.OwnYardLine}-{start.Down}-{start.Distance}-{play.Id}", model, offline: true);
            drive.SelectDefense(drive.Calls[samples.Count % drive.Calls.Count].Id);
            drive.Snap();
            int frame = 0;
            while (drive.Live && frame++ < 1800)
            {
                var delta = (drive.Actors.Ball.Holder?.Position ?? drive.Actors.Ball.Position) - drive.Linebacker.Position;
                input.Frame = new(Movement: delta.LengthSquared() > .01f ? Vector2.Normalize(delta) : Vector2.Zero, Sprint: true);
                drive.Update(1f / 60);
            }
            var result = drive.LastResult;
            if (result == null || drive.Live) failures++;
            else
            {
                if (result.Event.Stats?.PassAttempt == true) attempts++;
                if (result.Event.Stats?.Completion == true) completions++;
                if (result.Event.Reason == PlayEndReason.Interception) interceptions++;
                if (result.Event.Reason == PlayEndReason.Sack) sacks++;
                if (result.Gain >= start.Distance || result.Event.Reason == PlayEndReason.Touchdown) conversions++;
                gain += result.Gain;
            }
            samples.Add(new { Seed = seed, Team = team, start.OwnYardLine, start.Down, start.Distance,
                Call = play.Id, Outcome = result?.Event.Reason.ToString(), Gain = result?.Gain });
            if (samples.Count % 300 == 0) Console.WriteLine($"QB data {samples.Count} plays, {failures} failures");
        }
        log.CompleteAsync().GetAwaiter().GetResult();
        var report = new { Model = model.ModelId, InferenceBudget = "Offline deterministic evaluation",
            Plays = samples.Count, Failures = failures, Attempts = attempts,
            Completions = completions, Interceptions = interceptions, Sacks = sacks, Conversions = conversions,
            MeanGain = gain / samples.Count, Seconds = clock.Elapsed.TotalSeconds,
            Log = logPath, log.Dropped, log.Error, Samples = samples };
        File.WriteAllText(Path.Combine(directory, "evaluation.json"), JsonSerializer.Serialize(report,
            new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(JsonSerializer.Serialize(new { report.Model, report.Plays, report.Failures, report.Attempts,
            report.Completions, report.Interceptions, report.Sacks, report.Conversions, report.MeanGain, report.Dropped, report.Error }));
        return failures == 0 && log.Dropped == 0 && log.Error == null ? 0 : 1;
    }
}
