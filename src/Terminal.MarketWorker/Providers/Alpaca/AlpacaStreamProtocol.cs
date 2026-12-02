using System.Globalization;
using System.Text.Json;

namespace Terminal.MarketWorker.Providers.Alpaca;

internal abstract record StreamMessage;

/// <summary>success, error and subscription messages.</summary>
internal sealed record StreamControl(string Type, string? Text, int? Code) : StreamMessage;

internal sealed record StreamTrade(string Symbol, string TradeId, decimal Price, decimal Size, DateTimeOffset Time) : StreamMessage;

internal sealed record StreamQuote(string Symbol, decimal Bid, decimal BidSize, decimal Ask, decimal AskSize, DateTimeOffset Time) : StreamMessage;

/// <summary>b (minute bar), u (updated minute bar) or d (daily bar).</summary>
internal sealed record StreamBar(string Kind, string Symbol, DateTimeOffset Time, decimal Open, decimal High, decimal Low, decimal Close, decimal Volume, int TradeCount) : StreamMessage;

public sealed class StreamProtocolException(string message) : InvalidOperationException(message);

/// <summary>
/// Alpaca market data stream v2 messages: every frame is a JSON array of objects tagged by "T". Timestamps carry
/// nanoseconds, more than DateTimeOffset holds, so the fraction is cut to 100 ns before parsing.
/// </summary>
internal static class AlpacaStreamProtocol
{
    public const int ConnectionLimitExceeded = 406;
    private const int MaxFractionDigits = 7;
    private static readonly string[] Channels = ["trades", "quotes", "bars", "updatedBars", "dailyBars"];

    public static List<StreamMessage> Parse(ReadOnlyMemory<byte> frame)
    {
        using var document = JsonDocument.Parse(frame);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new StreamProtocolException("stream frame is not an array");
        }

        var messages = new List<StreamMessage>(document.RootElement.GetArrayLength());
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (Read(item) is { } message)
            {
                messages.Add(message);
            }
        }

        return messages;
    }

    public static byte[] Auth(string keyId, string secret) => Write(writer =>
    {
        writer.WriteString("action", "auth");
        writer.WriteString("key", keyId);
        writer.WriteString("secret", secret);
    });

    /// <summary>One symbol list for every channel: the live limit counts symbols, not channel subscriptions.</summary>
    public static byte[] Subscription(string action, IReadOnlyList<string> symbols) => Write(writer =>
    {
        writer.WriteString("action", action);
        foreach (var channel in Channels)
        {
            writer.WriteStartArray(channel);
            foreach (var symbol in symbols)
            {
                writer.WriteStringValue(symbol);
            }

            writer.WriteEndArray();
        }
    });

    public static DateTimeOffset ParseTime(string text)
    {
        var dot = text.IndexOf('.', StringComparison.Ordinal);
        if (dot >= 0)
        {
            var end = dot + 1;
            while (end < text.Length && char.IsAsciiDigit(text[end]))
            {
                end++;
            }

            if (end - dot - 1 > MaxFractionDigits)
            {
                text = string.Concat(text.AsSpan(0, dot + 1 + MaxFractionDigits), text.AsSpan(end));
            }
        }

        return DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUniversalTime();
    }

    private static StreamMessage? Read(JsonElement item) => item.GetProperty("T").GetString() switch
    {
        "t" => new StreamTrade(
            Text(item, "S"),
            item.GetProperty("i").GetRawText(),
            item.GetProperty("p").GetDecimal(),
            item.GetProperty("s").GetDecimal(),
            ParseTime(Text(item, "t"))),
        "q" => new StreamQuote(
            Text(item, "S"),
            item.GetProperty("bp").GetDecimal(),
            item.GetProperty("bs").GetDecimal(),
            item.GetProperty("ap").GetDecimal(),
            item.GetProperty("as").GetDecimal(),
            ParseTime(Text(item, "t"))),
        "b" or "u" or "d" => new StreamBar(
            item.GetProperty("T").GetString()!,
            Text(item, "S"),
            ParseTime(Text(item, "t")),
            item.GetProperty("o").GetDecimal(),
            item.GetProperty("h").GetDecimal(),
            item.GetProperty("l").GetDecimal(),
            item.GetProperty("c").GetDecimal(),
            item.GetProperty("v").GetDecimal(),
            item.TryGetProperty("n", out var count) ? count.GetInt32() : 0),
        "success" or "error" or "subscription" => new StreamControl(
            item.GetProperty("T").GetString()!,
            item.TryGetProperty("msg", out var text) ? text.GetString() : null,
            item.TryGetProperty("code", out var code) ? code.GetInt32() : null),
        _ => null,
    };

    private static string Text(JsonElement item, string name) =>
        item.GetProperty(name).GetString() ?? throw new StreamProtocolException($"field {name} is null");

    private static byte[] Write(Action<Utf8JsonWriter> body)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            body(writer);
            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }
}

internal sealed record SubscriptionPlan(IReadOnlyList<string> Add, IReadOnlyList<string> Remove, IReadOnlyList<string> Limited);

internal static class StreamSubscriptions
{
    /// <summary>
    /// plan-05 §4: keep what is still wanted, drop what is not (demand already includes the 60 s grace), add new
    /// symbols until the limit; whatever does not fit is reported as limited and not subscribed.
    /// </summary>
    public static SubscriptionPlan Plan(IReadOnlySet<string> current, IEnumerable<string> demanded, int limit)
    {
        var wanted = demanded.ToHashSet(StringComparer.Ordinal);
        var remove = current.Where(symbol => !wanted.Contains(symbol)).Order(StringComparer.Ordinal).ToList();
        var room = Math.Max(0, limit - (current.Count - remove.Count));
        var candidates = wanted.Where(symbol => !current.Contains(symbol)).Order(StringComparer.Ordinal).ToList();
        return new SubscriptionPlan(candidates.Take(room).ToList(), remove, candidates.Skip(room).ToList());
    }
}

internal static class ReconnectBackoff
{
    public static readonly TimeSpan Initial = TimeSpan.FromSeconds(1);

    /// <summary>plan-05 §4: after 406 (one connection already open) the first wait is 30 s.</summary>
    public static readonly TimeSpan AfterConnectionLimit = TimeSpan.FromSeconds(30);

    public static readonly TimeSpan Max = TimeSpan.FromMinutes(5);
    private const double JitterShare = 0.2;

    /// <summary>Exponential from the start delay, plus up to 20 % jitter, never above five minutes; jitter only adds.</summary>
    public static TimeSpan Next(int failures, TimeSpan start, double random)
    {
        var exponent = Math.Clamp(failures - 1, 0, 16);
        var delay = Math.Min(start.TotalMilliseconds * Math.Pow(2, exponent), Max.TotalMilliseconds);
        var jittered = delay * (1 + (JitterShare * Math.Clamp(random, 0, 1)));
        return TimeSpan.FromMilliseconds(Math.Min(jittered, Max.TotalMilliseconds));
    }
}
