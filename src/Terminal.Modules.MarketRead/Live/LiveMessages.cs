using MessagePack;

namespace Terminal.Modules.MarketRead.Live;

/// <summary>plan-00 §11 states a price surface can be in; the client turns each into its label.</summary>
public static class DataStatus
{
    public const string Live = "live";
    public const string Stale = "stale";
    public const string Closed = "closed";
    public const string Disconnected = "disconnected";
    public const string None = "none";

    /// <summary>plan-05 §5: the provider budget is used up; the last stored data and its time stay on screen.</summary>
    public const string BudgetExhausted = "budget_exhausted";

    /// <summary>The last refresh failed (the reason travels on the feed status).</summary>
    public const string Failed = "failed";

    /// <summary>The live stream already carries its maximum number of symbols; this one is not streamed.</summary>
    public const string LiveLimit = "live_limit";
}

// One shape for HTTP (JSON, camelCase) and SignalR (MessagePack, the same keys). Prices travel as decimal strings;
// clients convert to numbers only when handing data to a chart. Times are Unix milliseconds (quotes) or seconds (bars).

[MessagePackObject]
public sealed record QuoteMessage(
    [property: Key("instrumentId")] Guid InstrumentId,
    [property: Key("feed")] string Feed,
    [property: Key("bid")] string? Bid,
    [property: Key("ask")] string? Ask,
    [property: Key("last")] string? Last,
    [property: Key("changePct")] string? ChangePct,
    [property: Key("asOf")] long? AsOf,
    [property: Key("status")] string Status,
    [property: Key("seq")] long Seq);

[MessagePackObject]
public sealed record BarMessage(
    [property: Key("instrumentId")] Guid InstrumentId,
    [property: Key("feed")] string Feed,
    [property: Key("interval")] string Interval,
    [property: Key("time")] long Time,
    [property: Key("open")] string Open,
    [property: Key("high")] string High,
    [property: Key("low")] string Low,
    [property: Key("close")] string Close,
    [property: Key("volume")] string Volume,
    [property: Key("isFinal")] bool IsFinal,
    [property: Key("revision")] int Revision,
    [property: Key("seq")] long Seq);

/// <summary>One feed's state. The provider fields are null for the synthetic feed.</summary>
[MessagePackObject]
public sealed record StatusMessage(
    [property: Key("feed")] string Feed,
    [property: Key("status")] string Status,
    [property: Key("openMarkets")] IReadOnlyList<string> OpenMarkets,
    [property: Key("asOf")] long AsOf,
    [property: Key("markets")] IReadOnlyList<string> Markets,
    [property: Key("reason")] string? Reason,
    [property: Key("lastSuccessAt")] long? LastSuccessAt,
    [property: Key("lastDataAt")] long? LastDataAt,
    [property: Key("liveSymbols")] int? LiveSymbols,
    [property: Key("liveLimit")] int? LiveLimit);

[MessagePackObject]
public sealed record ResyncMessage([property: Key("reason")] string Reason);

[MessagePackObject]
public sealed record SubscribeResult(
    [property: Key("feed")] string Feed,
    [property: Key("status")] string Status);

public static class LiveMethods
{
    public const string Quote = "quote";
    public const string Bar = "bar";
    public const string BarRevised = "barRevised";
    public const string Status = "status";
    public const string Resync = "resync";
}

public static class LiveChannels
{
    public const string Quote = "quote";
    public const string Bar = "bar";

    public static string QuoteGroup(string feed, Guid instrumentId) => $"q:{feed}:{instrumentId}";

    public static string BarGroup(string feed, Guid instrumentId, string interval) => $"b:{feed}:{instrumentId}:{interval}";
}
