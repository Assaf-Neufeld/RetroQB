using System.Diagnostics;
using System.Text.Json;
using RetroQB.AI;

namespace RetroQB.Tests;

public class QuarterbackTransformerTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void NativeInferenceMatchesExportedPytorchLogits()
    {
        using var stream = typeof(QuarterbackTransformerTests).Assembly.GetManifestResourceStream("quarterback-parity.json")!;
        using var data = JsonDocument.Parse(stream);
        var tokens = data.RootElement.GetProperty("tokens");
        var logits = data.RootElement.GetProperty("logits");
        for (int i = 0; i < tokens.GetArrayLength(); i++)
        {
            int[] input = tokens[i].EnumerateArray().Select(x => x.GetInt32()).ToArray();
            QuarterbackTransformer.Shared.GetLogits(input, out float wait, out float pass);
            Assert.InRange(MathF.Abs(wait - logits[i][0].GetSingle()), 0, .0001f);
            Assert.InRange(MathF.Abs(pass - logits[i][1].GetSingle()), 0, .0001f);
        }
    }

    [Fact]
    public void RepeatedInferenceHasNoHeapAllocationAndIsDeterministic()
    {
        int[] tokens = [0, 1, 18, 51, 52, 70, 72, 73, 75, 92];
        var model = QuarterbackTransformer.Shared;
        float expected = model.Evaluate(tokens);
        for (int i = 0; i < 100; i++) model.Evaluate(tokens);
        long start = Stopwatch.GetTimestamp();
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        float last = 0;
        for (int i = 0; i < 1000; i++) last = model.Evaluate(tokens);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
        double milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Assert.Equal(expected, last);
        Assert.Equal(0, allocated);
        output.WriteLine($"Mean candidate inference {milliseconds / 1000:F4} ms over 1000 runs. Allocated {allocated} bytes.");
    }

    [Fact]
    public void ModelAndTokenValidationRejectIncompatibleInputs()
    {
        using var stream = new MemoryStream(new byte[64]);
        Assert.Throws<InvalidDataException>(() => new QuarterbackTransformer(stream));
        Assert.Throws<ArgumentException>(() => QuarterbackTransformer.Shared.Evaluate([0]));
        Assert.Throws<ArgumentOutOfRangeException>(() => QuarterbackTransformer.Shared.Evaluate([0, 1, 18, 51, 52, 70, 72, 73, 75, 95]));
    }

    [Fact]
    public void SmallPositiveDistanceToMarkerStaysShortOfConversion()
    {
        Span<int> tokens = stackalloc int[QuarterbackTransformer.Length];
        QuarterbackTransformer.Encode(tokens, 0, 0, 4, 0, true, true, true, .01f);
        Assert.Equal(76, tokens[8]);
        QuarterbackTransformer.Encode(tokens, 0, 0, 4, 0, true, true, true, 0);
        Assert.Equal(75, tokens[8]);
    }
}
