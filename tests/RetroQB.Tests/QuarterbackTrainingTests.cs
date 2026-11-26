using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using RetroQB.AI;
using RetroQB.Gameplay;
using RetroQB.Gameplay.Defense;
using RetroQB.Development;

namespace RetroQB.Tests;

public class QuarterbackTrainingTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void ExpiredBudgetStopsInferenceAndKeepsOnlyLegalOpenTargets()
    {
        Assert.Throws<TimeoutException>(() => QuarterbackTransformer.Shared.Evaluate(
            [0, 1, 18, 51, 52, 70, 72, 73, 75, 92], Stopwatch.GetTimestamp() - 1));
        var receiver = new ReceiverRead(2, new(10, 40), Vector2.Zero, true, false);
        var view = new QuarterbackObservation(new(25, 25), 30, true, [receiver], []);
        var history = new List<QuarterbackReadLog>();
        Assert.Equal(2, QuarterbackDecisionModel.ChooseTarget(view, 0, 100, 1,
            history: history, budgetMilliseconds: 0));
        Assert.True(history.Single().TimedOut);
        Assert.Null(QuarterbackDecisionModel.ChooseTarget(view with { Reads = [receiver with { Developed = false }] },
            0, 100, 1, budgetMilliseconds: 0));
        Assert.Null(QuarterbackDecisionModel.ChooseTarget(view with { Defenders = [receiver.Position] },
            0, 100, 1, budgetMilliseconds: 0));
    }

    [Fact]
    public async Task CompletedPlayPersistsExecutedDecisionAndOutcomeWithModelIdentity()
    {
        string path = Path.Combine(Path.GetTempPath(), $"qb-history-{Guid.NewGuid():N}.jsonl");
        using var log = new QuarterbackTrainingLog(path);
        var input = new ScriptedInput();
        var drive = new DefensiveDrive(input, 13001, fixedCall: "pass.gun-doubles.drive", engine: DefensiveEngineMode.Production);
        drive.EnableDecisionTraining(log, "history-test");
        drive.Snap();
        for (int frame = 0; drive.Live && frame < 1800; frame++) drive.Update(1f / 60);
        Assert.False(drive.Live);
        await log.CompleteAsync();
        var saved = JsonSerializer.Deserialize<QuarterbackPlayLog>(Assert.Single(File.ReadAllLines(path)))!;
        Assert.Equal(QuarterbackTransformer.Shared.ModelId, saved.ModelId);
        Assert.Equal(drive.LastResult!.Event.Reason.ToString(), saved.Outcome);
        Assert.Equal(drive.LastResult.Gain, saved.Gain);
        Assert.Equal(drive.Throws, saved.Decisions.Count(d => d.ThrowExecuted));
        Assert.All(saved.Decisions.Where(d => d.ThrowExecuted && !d.TimedOut), d =>
            Assert.Contains(d.Candidates, c => c.Receiver == d.SelectedReceiver));
        Assert.False(log.TryRecord(saved));
        Assert.Equal(1, log.Dropped);
        File.Delete(path);
    }

    [Fact]
    public async Task UnwritableLogDisablesRecordingWithoutFailingGameplay()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"qb-invalid-log-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        using var log = new QuarterbackTrainingLog(directory);
        await log.CompleteAsync();
        Assert.NotNull(log.Error);
        Directory.Delete(directory);
    }

    [Fact]
    public void MeasureFiveCandidateDecisionLatency()
    {
        var reads = Enumerable.Range(0, 5)
            .Select(i => new ReceiverRead(i, new Vector2(6 + i * 10, 40), Vector2.Zero, true, false)).ToArray();
        var view = new QuarterbackObservation(new(26, 25), 30, true, reads, []);
        for (int i = 0; i < 200; i++) QuarterbackDecisionModel.ChooseTarget(view, 0, 3, 1);
        double[] times = new double[2000];
        var history = new List<QuarterbackReadLog>();
        int timeouts = 0;
        for (int i = 0; i < times.Length; i++)
        {
            history.Clear();
            QuarterbackDecisionModel.ChooseTarget(view, 0, 3, 1, history: history);
            times[i] = history[0].Milliseconds;
            if (history[0].TimedOut) timeouts++;
        }
        Array.Sort(times);
        output.WriteLine($"Five candidates, 4 ms cooperative budget. Mean {times.Average():F4} ms, " +
            $"p95 {times[1900]:F4}, p99 {times[1980]:F4}, max {times[^1]:F4}, fallbacks {timeouts}/{times.Length}.");
    }
}
