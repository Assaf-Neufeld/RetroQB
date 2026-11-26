using System.Text.Json;
using System.Threading.Channels;

namespace RetroQB.AI;

internal sealed record QuarterbackCandidateLog(int Receiver, int[] Tokens, float Score);
internal sealed record QuarterbackReadLog(float Seconds, int? SelectedReceiver,
    QuarterbackCandidateLog[] Candidates, double Milliseconds, bool TimedOut)
{
    public bool ThrowExecuted { get; set; }
}
internal sealed record QuarterbackPlayLog(int Schema, string GameId, long PlayId, string ModelId,
    string Source, int Seed, string Offense, string Defense, string Call, int Down, float Distance,
    float OwnYardLine, string Outcome, float Gain, bool Completion, bool FirstDown,
    QuarterbackReadLog[] Decisions);

/// <summary>Bounded, nonblocking producer. Serialization and disk I/O run on a background consumer.</summary>
internal sealed class QuarterbackTrainingLog : IDisposable
{
    internal static QuarterbackTrainingLog? Active { get; set; }
    private readonly Channel<QuarterbackPlayLog> _queue;
    private readonly Task _writer;
    private int _dropped;
    internal int Dropped => Volatile.Read(ref _dropped);
    internal string? Error { get; private set; }

    internal QuarterbackTrainingLog(string path, int capacity = 64)
    {
        _queue = Channel.CreateBounded<QuarterbackPlayLog>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true, FullMode = BoundedChannelFullMode.Wait, AllowSynchronousContinuations = false
        });
        _writer = Task.Run(async () =>
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read,
                    65536, FileOptions.Asynchronous);
                await using var writer = new StreamWriter(file);
                await foreach (var play in _queue.Reader.ReadAllAsync())
                {
                    await writer.WriteLineAsync(JsonSerializer.Serialize(play));
                    await writer.FlushAsync();
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                Error = error.Message;
                _queue.Writer.TryComplete();
                while (_queue.Reader.TryRead(out _)) Interlocked.Increment(ref _dropped);
            }
        });
    }

    internal bool TryRecord(QuarterbackPlayLog play)
    {
        if (_queue.Writer.TryWrite(play)) return true;
        Interlocked.Increment(ref _dropped);
        return false;
    }

    internal async Task CompleteAsync()
    {
        _queue.Writer.TryComplete();
        await _writer;
    }

    public void Dispose()
    {
        _queue.Writer.TryComplete();
        // Only application shutdown waits, with a bounded grace period.
        _writer.Wait(TimeSpan.FromMilliseconds(500));
    }
}
