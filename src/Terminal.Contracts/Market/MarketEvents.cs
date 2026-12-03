using System.Text.Json;
using System.Text.Json.Serialization;

namespace Terminal.Contracts.Market;

public static class MarketTopics
{
    public const string Trades = "market.trades.v1";
    public const string Quotes = "market.quotes.v1";

    /// <summary>
    /// Every instrument's latest quote at most once per 250 ms, conflated by the worker from market.quotes.v1. The live
    /// fan-out reads this instead of the raw stream; consumers that need every quote (fills, alerts, quote cache) do not.
    /// </summary>
    public const string QuotesLive = "market.quotes.live.v1";
    public const string Bars = "market.bars.v1";
    public const string Snapshots = "market.snapshots.v1";
    public const string DeadLetter = "dlq.v1";

    /// <summary>Messages above this size are refused by producers and dead-lettered by consumers.</summary>
    public const int MaxMessageBytes = 64 * 1024;
}

public static class Feeds
{
    public const string Synthetic = "synthetic";
    public const string AlpacaIex = "alpaca-iex";
    public const string ApinoktamSnapshot = "apinoktam-snapshot";
}

public static class BarIntervals
{
    public const string OneMinute = "1m";
    public const string FiveMinutes = "5m";
    public const string FifteenMinutes = "15m";
    public const string OneHour = "1h";
    public const string OneDay = "1d";

    public static readonly IReadOnlyList<string> All = [OneMinute, FiveMinutes, FifteenMinutes, OneHour, OneDay];

    /// <summary>
    /// How long after its bucket ends a bar can still be revised by a late trade: the bar builder's default
    /// BarBuilder:LateWindow, which the API also uses to tell a settled history page from one that may still change.
    /// </summary>
    public static readonly TimeSpan DefaultLateWindow = TimeSpan.FromMinutes(2);

    public static bool IsValid(string? interval) => interval is not null && All.Contains(interval);

    /// <summary>The longest a bucket of this interval can last (a daily bucket is one session, at most a day).</summary>
    public static TimeSpan MaxSpan(string interval) => interval switch
    {
        OneMinute => TimeSpan.FromMinutes(1),
        FiveMinutes => TimeSpan.FromMinutes(5),
        FifteenMinutes => TimeSpan.FromMinutes(15),
        OneHour => TimeSpan.FromHours(1),
        _ => TimeSpan.FromDays(1),
    };
}

public enum MarketEventType
{
    [JsonStringEnumMemberName("snapshot")]
    Snapshot,

    [JsonStringEnumMemberName("trade")]
    Trade,

    [JsonStringEnumMemberName("quote")]
    Quote,

    [JsonStringEnumMemberName("bar")]
    Bar,

    [JsonStringEnumMemberName("bar_revised")]
    BarRevised,

    [JsonStringEnumMemberName("correction")]
    Correction,
}

/// <summary>The envelope every provider event travels in on market.trades.v1 and market.quotes.v1.</summary>
public sealed record MarketEvent
{
    public const int CurrentSchemaVersion = 1;

    public required Guid EventId { get; init; }
    public required MarketEventType EventType { get; init; }
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public required Guid InstrumentId { get; init; }
    public required string Source { get; init; }
    public required string Feed { get; init; }
    public required DateTimeOffset ExchangeTime { get; init; }
    public required DateTimeOffset ReceivedAt { get; init; }
    public required long ProviderSequence { get; init; }
    public string? ProviderTradeId { get; init; }
    public decimal? Price { get; init; }
    public decimal? Quantity { get; init; }
    public decimal? Bid { get; init; }
    public decimal? BidSize { get; init; }
    public decimal? Ask { get; init; }
    public decimal? AskSize { get; init; }
    public required Guid CorrelationId { get; init; }
}

/// <summary>A bar change on market.bars.v1: open-bar updates, closes (IsFinal) and revisions.</summary>
public sealed record BarEvent
{
    public required Guid EventId { get; init; }
    public required MarketEventType EventType { get; init; }
    public int SchemaVersion { get; init; } = MarketEvent.CurrentSchemaVersion;
    public required Guid InstrumentId { get; init; }
    public required string Feed { get; init; }
    public required string Interval { get; init; }
    public required DateTimeOffset BucketStart { get; init; }
    public required decimal Open { get; init; }
    public required decimal High { get; init; }
    public required decimal Low { get; init; }
    public required decimal Close { get; init; }
    public required decimal Volume { get; init; }
    public required int TradeCount { get; init; }
    public required int Revision { get; init; }
    public required string Source { get; init; }
    public required DateOnly SessionDate { get; init; }
    public required bool IsFinal { get; init; }
    public required long Seq { get; init; }
}

/// <summary>
/// A periodic snapshot on market.snapshots.v1 (apinoktam). It is never a trade and never builds a bar; ExchangeTime
/// is null when the provider does not say when the price was set, and only ReceivedAt is known then.
/// </summary>
public sealed record SnapshotEvent
{
    public required Guid EventId { get; init; }
    public MarketEventType EventType { get; init; } = MarketEventType.Snapshot;
    public int SchemaVersion { get; init; } = MarketEvent.CurrentSchemaVersion;
    public required Guid InstrumentId { get; init; }
    public required string Source { get; init; }
    public required string Feed { get; init; }
    public DateTimeOffset? ExchangeTime { get; init; }
    public required DateTimeOffset ReceivedAt { get; init; }
    public required long ProviderSequence { get; init; }
    public required decimal Price { get; init; }
    public decimal? Bid { get; init; }
    public decimal? Ask { get; init; }
    public decimal? ChangePct { get; init; }
    public required Guid CorrelationId { get; init; }
}

/// <summary>Bar sources as stored in market.bars.source and carried on BarEvent.Source.</summary>
public static class BarSources
{
    public const string Trades = "trades";
    public const string History = "history";
    public const string Derived = "derived";

    /// <summary>The provider's own (official) bar, stored in place of the provisional trade-built one.</summary>
    public const string Provider = "provider";

    /// <summary>A provider bar as received, before the worker stored it; only the provider-bar applier reads it.</summary>
    public const string ProviderRaw = "provider-raw";
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true)]
[JsonSerializable(typeof(MarketEvent))]
[JsonSerializable(typeof(SnapshotEvent))]
[JsonSerializable(typeof(BarEvent))]
public sealed partial class MarketJsonContext : JsonSerializerContext;
