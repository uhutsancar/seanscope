using System.Diagnostics;
using System.Globalization;
using MessagePack;

namespace Terminal.LoadSmoke;

internal sealed record CsrfToken(string Token);

internal sealed record InstrumentRow(Guid Id, string Symbol);

/// <summary>Only the fields the measurement needs; MessagePack skips the other keys the server sends.</summary>
[MessagePackObject]
public sealed record QuoteFrame([property: Key("asOf")] long? AsOf);

[MessagePackObject]
public sealed record ResyncFrame([property: Key("reason")] string Reason);

[MessagePackObject]
public sealed record SubscribeFrame([property: Key("status")] string Status);

internal sealed record SmokeOptions(
    Uri ApiUrl,
    int Connections,
    IReadOnlyList<string> Symbols,
    TimeSpan Duration,
    TimeSpan SampleEvery,
    int? ApiPid)
{
    public static readonly string[] QuoteChannel = ["quote"];

    private static readonly string[] DefaultSymbols =
    [
        "THYAO", "GARAN", "AKBNK", "ASELS", "BIMAS", "EREGL", "KCHOL", "SISE", "TUPRS", "FROTO",
        "AAPL", "MSFT", "NVDA", "AMZN", "GOOGL", "META", "TSLA", "AMD", "NFLX", "JPM",
    ];

    /// <summary>--api=URL --connections=N --symbols=N --seconds=N --sample=N --api-pid=PID</summary>
    public static SmokeOptions Parse(string[] args)
    {
        var values = args
            .Select(arg => arg.Split('=', 2))
            .Where(pair => pair.Length == 2)
            .ToDictionary(pair => pair[0].TrimStart('-'), pair => pair[1], StringComparer.Ordinal);
        int Number(string key, int fallback) =>
            values.TryGetValue(key, out var text) ? int.Parse(text, CultureInfo.InvariantCulture) : fallback;
        return new SmokeOptions(
            new Uri(values.GetValueOrDefault("api", "https://localhost:5181")),
            Number("connections", 200),
            DefaultSymbols.Take(Number("symbols", 20)).ToList(),
            TimeSpan.FromSeconds(Number("seconds", 300)),
            TimeSpan.FromSeconds(Number("sample", 15)),
            values.ContainsKey("api-pid") ? Number("api-pid", 0) : null);
    }
}

/// <summary>One-millisecond buckets up to a minute: enough for p50/p95 without keeping every sample.</summary>
internal sealed class AgeHistogram
{
    private const int MaxMilliseconds = 60_000;
    private readonly long[] buckets = new long[MaxMilliseconds + 1];
    private long count;
    private long resyncs;
    private long max;

    public long Count => Interlocked.Read(ref count);

    public long Resyncs => Interlocked.Read(ref resyncs);

    public long Max => Interlocked.Read(ref max);

    public void Record(long? asOf)
    {
        if (asOf is not { } at)
        {
            return;
        }

        var age = Math.Clamp(TimeProvider.System.GetUtcNow().ToUnixTimeMilliseconds() - at, 0, MaxMilliseconds);
        Interlocked.Increment(ref buckets[age]);
        Interlocked.Increment(ref count);
        var seen = Interlocked.Read(ref max);
        while (age > seen)
        {
            var previous = Interlocked.CompareExchange(ref max, age, seen);
            if (previous == seen)
            {
                break;
            }

            seen = previous;
        }
    }

    public void RecordResync() => Interlocked.Increment(ref resyncs);

    public long Percentile(double share)
    {
        var target = (long)Math.Ceiling(Count * share);
        long running = 0;
        for (var ms = 0; ms < buckets.Length && target > 0; ms++)
        {
            running += Interlocked.Read(ref buckets[ms]);
            if (running >= target)
            {
                return ms;
            }
        }

        return 0;
    }
}

/// <summary>The API process's working set over the run, when its process id is given.</summary>
internal sealed class MemorySampler(int? pid)
{
    private readonly List<double> samples = [];

    public double LastMegabytes => samples.Count == 0 ? 0 : samples[^1];

    public void Sample()
    {
        if (pid is not { } id)
        {
            return;
        }

        using var process = Process.GetProcessById(id);
        samples.Add(process.WorkingSet64 / 1024.0 / 1024.0);
    }

    public string Summary() => samples.Count == 0
        ? "MEMORY not sampled (pass --api-pid=<pid>)"
        : string.Create(
            CultureInfo.InvariantCulture,
            $"MEMORY first={samples[0]:F0}MB last={samples[^1]:F0}MB max={samples.Max():F0}MB samples=[{string.Join(", ", samples.Select(s => s.ToString("F0", CultureInfo.InvariantCulture)))}]");
}
