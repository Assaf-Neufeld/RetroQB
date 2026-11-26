using System.Numerics;
using System.Diagnostics;
using System.Security.Cryptography;

namespace RetroQB.AI;

/// <summary>CPU inference for the trained, causal football action transformer.</summary>
internal sealed class QuarterbackTransformer
{
    internal const int Vocabulary = 95, Length = 10, Width = 32, Heads = 4, Hidden = 64;
    internal const int WaitToken = 93, ThrowToken = 94;
    internal static QuarterbackTransformer Shared => Instance.Value;
    private static readonly Lazy<QuarterbackTransformer> Instance = new(() =>
    {
        using var stream = typeof(QuarterbackTransformer).Assembly.GetManifestResourceStream("quarterback.fqbt")
            ?? throw new InvalidDataException("The embedded quarterback model is missing.");
        return new QuarterbackTransformer(stream);
    });

    private sealed record Layer(float[] Norm1, float[] Norm1Bias, float[] Qkv, float[] QkvBias,
        float[] Projection, float[] ProjectionBias, float[] Norm2, float[] Norm2Bias,
        float[] Up, float[] UpBias, float[] Down, float[] DownBias);

    private readonly float[] _tokens, _positions, _norm, _normBias, _output, _outputBias;
    private readonly Layer[] _layers;
    internal string ModelId { get; }

    internal QuarterbackTransformer(Stream stream)
    {
        long start = stream.Position;
        ModelId = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        stream.Position = start;
        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        if (new string(reader.ReadChars(4)) != "FQBT") throw new InvalidDataException("Invalid quarterback model magic.");
        foreach (int expected in new[] { 1, Vocabulary, Length, Width, Heads, Hidden, 2, 30 })
            if (reader.ReadInt32() != expected) throw new InvalidDataException("Unsupported quarterback model format.");
        _tokens = Read(Vocabulary * Width);
        _positions = Read(Length * Width);
        _layers = new Layer[2];
        for (int i = 0; i < _layers.Length; i++)
            _layers[i] = new(Read(Width), Read(Width), Read(3 * Width * Width), Read(3 * Width),
                Read(Width * Width), Read(Width), Read(Width), Read(Width),
                Read(Hidden * Width), Read(Hidden), Read(Width * Hidden), Read(Width));
        _norm = Read(Width);
        _normBias = Read(Width);
        _output = Read(Vocabulary * Width);
        _outputBias = Read(Vocabulary);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Unexpected quarterback model data.");

        float[] Read(int count)
        {
            if (reader.ReadInt32() != count) throw new InvalidDataException("Invalid quarterback tensor shape.");
            var values = new float[count];
            for (int i = 0; i < count; i++)
            {
                values[i] = reader.ReadSingle();
                if (!float.IsFinite(values[i])) throw new InvalidDataException("Non-finite quarterback weight.");
            }
            return values;
        }
    }

    internal static void Encode(Span<int> tokens, float urgency, float elapsed, float window,
        float flight, bool primary, bool outlet, bool mustConvert, float yardsShort)
    {
        tokens[0] = 0;
        tokens[1] = 1 + Bin(urgency);
        tokens[2] = 18 + Bin(elapsed);
        tokens[3] = 35 + Bin(window / 4);
        tokens[4] = 52 + Bin(flight);
        tokens[5] = primary ? 70 : 69;
        tokens[6] = outlet ? 72 : 71;
        tokens[7] = mustConvert ? 74 : 73;
        tokens[8] = 75 + (yardsShort > 0 ? Math.Max(1, Bin(yardsShort / 6)) : 0);
        tokens[9] = 92;
    }

    private static int Bin(float value) => (int)MathF.Floor(Math.Clamp(value, 0, 1) * 16 + .5f);

    /// <summary>Returns THROW minus WAIT logits. Positive values favor throwing.</summary>
    internal float Evaluate(ReadOnlySpan<int> tokens, long deadline = long.MaxValue)
    {
        GetLogits(tokens, out float wait, out float pass, deadline);
        return pass - wait;
    }

    internal void GetLogits(ReadOnlySpan<int> tokens, out float wait, out float pass, long deadline = long.MaxValue)
    {
        CheckDeadline(deadline);
        if (tokens.Length != Length) throw new ArgumentException("Expected ten football tokens.", nameof(tokens));
        Span<float> x = stackalloc float[Length * Width];
        Span<float> normalized = stackalloc float[Length * Width];
        Span<float> qkv = stackalloc float[Length * Width * 3];
        Span<float> attention = stackalloc float[Length * Width];
        Span<float> projected = stackalloc float[Length * Width];
        Span<float> hidden = stackalloc float[Length * Hidden];
        for (int row = 0; row < Length; row++)
        {
            if ((uint)tokens[row] >= Vocabulary) throw new ArgumentOutOfRangeException(nameof(tokens));
            for (int col = 0; col < Width; col++)
                x[row * Width + col] = _tokens[tokens[row] * Width + col] + _positions[row * Width + col];
        }
        foreach (var layer in _layers)
        {
            Normalize(x, normalized, layer.Norm1, layer.Norm1Bias);
            Linear(normalized, qkv, Width, 3 * Width, layer.Qkv, layer.QkvBias, deadline);
            Attend(qkv, attention, deadline);
            Linear(attention, projected, Width, Width, layer.Projection, layer.ProjectionBias, deadline);
            Add(x, projected);
            Normalize(x, normalized, layer.Norm2, layer.Norm2Bias);
            Linear(normalized, hidden, Width, Hidden, layer.Up, layer.UpBias, deadline);
            for (int i = 0; i < hidden.Length; i++) hidden[i] = MathF.Max(0, hidden[i]);
            Linear(hidden, projected, Hidden, Width, layer.Down, layer.DownBias, deadline);
            Add(x, projected);
        }
        Normalize(x, normalized, _norm, _normBias);
        var last = normalized.Slice((Length - 1) * Width, Width);
        wait = Dot(last, _output.AsSpan(WaitToken * Width, Width)) + _outputBias[WaitToken];
        pass = Dot(last, _output.AsSpan(ThrowToken * Width, Width)) + _outputBias[ThrowToken];
    }

    private static void Normalize(ReadOnlySpan<float> input, Span<float> output, float[] weight, float[] bias)
    {
        for (int row = 0; row < Length; row++)
        {
            var values = input.Slice(row * Width, Width);
            float mean = 0, variance = 0;
            foreach (float value in values) mean += value;
            mean /= Width;
            foreach (float value in values) variance += (value - mean) * (value - mean);
            float scale = 1 / MathF.Sqrt(variance / Width + 1e-5f);
            for (int col = 0; col < Width; col++)
                output[row * Width + col] = (values[col] - mean) * scale * weight[col] + bias[col];
        }
    }

    private static void Linear(ReadOnlySpan<float> input, Span<float> output, int inputWidth,
        int outputWidth, float[] weight, float[] bias, long deadline)
    {
        for (int row = 0; row < Length; row++)
        {
            CheckDeadline(deadline);
            for (int col = 0; col < outputWidth; col++)
                output[row * outputWidth + col] = Dot(input.Slice(row * inputWidth, inputWidth),
                    weight.AsSpan(col * inputWidth, inputWidth)) + bias[col];
        }
    }

    private static void Attend(ReadOnlySpan<float> qkv, Span<float> output, long deadline)
    {
        const int headWidth = Width / Heads;
        Span<float> scores = stackalloc float[Length];
        output.Clear();
        for (int row = 0; row < Length; row++)
        for (int head = 0; head < Heads; head++)
        {
            CheckDeadline(deadline);
            var query = qkv.Slice(row * 3 * Width + head * headWidth, headWidth);
            float maximum = float.NegativeInfinity, sum = 0;
            for (int previous = 0; previous <= row; previous++)
            {
                var key = qkv.Slice(previous * 3 * Width + Width + head * headWidth, headWidth);
                scores[previous] = Dot(query, key) / MathF.Sqrt(headWidth);
                maximum = MathF.Max(maximum, scores[previous]);
            }
            for (int previous = 0; previous <= row; previous++)
            {
                scores[previous] = MathF.Exp(scores[previous] - maximum);
                sum += scores[previous];
            }
            for (int previous = 0; previous <= row; previous++)
            for (int col = 0; col < headWidth; col++)
                output[row * Width + head * headWidth + col] += scores[previous] / sum
                    * qkv[previous * 3 * Width + 2 * Width + head * headWidth + col];
        }
    }

    private static void CheckDeadline(long deadline)
    {
        if (Stopwatch.GetTimestamp() >= deadline) throw new TimeoutException("Quarterback inference budget expired.");
    }

    private static void Add(Span<float> values, ReadOnlySpan<float> addition)
    {
        for (int i = 0; i < values.Length; i++) values[i] += addition[i];
    }

    private static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var sum = Vector<float>.Zero;
        int i = 0;
        for (; i <= a.Length - Vector<float>.Count; i += Vector<float>.Count)
            sum += new Vector<float>(a.Slice(i)) * new Vector<float>(b.Slice(i));
        float result = Vector.Sum(sum);
        for (; i < a.Length; i++) result += a[i] * b[i];
        return result;
    }
}
