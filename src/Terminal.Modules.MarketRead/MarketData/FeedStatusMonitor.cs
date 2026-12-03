using System.Collections.Frozen;
using System.Globalization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.Modules.MarketRead.Live;

namespace Terminal.Modules.MarketRead.MarketData;

/// <summary>One feed's heartbeat as the worker last wrote it (feed-status:{feed}).</summary>
internal sealed record FeedState(
    string Feed,
    IReadOnlyList<string> Markets,
    string Status,
    IReadOnlyList<string> OpenMarkets,
    long HeartbeatAt,
    string? Reason,
    long? LastSuccessAt,
    long? LastDataAt,
    int? LiveSymbols,
    int? LiveLimit)
{
    public StatusMessage ToMessage() =>
        new(Feed, Status, OpenMarkets, HeartbeatAt, Markets, Reason, LastSuccessAt, LastDataAt, LiveSymbols, LiveLimit);
}

/// <summary>Which feed serves each market, from the Market:* settings (no secrets).</summary>
internal sealed class MarketFeeds(IOptions<MarketModeOptions> options)
{
    public string For(string market) => options.Value.FeedFor(market);

    public IReadOnlyList<(string Feed, IReadOnlyList<string> Markets)> Active => options.Value.ActiveFeeds();
}

/// <summary>
/// Reads every active feed's heartbeat every two seconds and tells each connected client when one changes.
/// For the live IEX feed it also knows which instruments the stream leader has upstream,
/// so a 31st symbol is reported as "live limit full" instead of quietly showing nothing.
/// </summary>
internal sealed class FeedStatusMonitor(
    IConnectionMultiplexer redis,
    LiveSubscriptions subscriptions,
    MarketFeeds feeds,
    MarketReadMetrics metrics,
    TimeProvider time) : BackgroundService
{
    public static readonly TimeSpan QuoteStaleAfter = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan DisconnectedAfter = TimeSpan.FromSeconds(15);

    private volatile FrozenDictionary<string, FeedState> states = FrozenDictionary<string, FeedState>.Empty;
    private volatile FrozenSet<Guid> liveSymbols = FrozenSet<Guid>.Empty;

    public IReadOnlyCollection<FeedState> Current => states.Values;

    public FeedState For(string market)
    {
        var feed = feeds.For(market);
        return states.TryGetValue(feed, out var state) ? state : Disconnected(feed, [market], 0);
    }

    /// <summary>The state one instrument's prices are in right now.</summary>
    public string StatusFor(string market, long? asOfMilliseconds, Guid? instrumentId = null)
    {
        var feed = For(market);
        if (feed.Status == DataStatus.Disconnected)
        {
            return DataStatus.Disconnected;
        }

        if (feed.Feed == Feeds.ApinoktamSnapshot && ProviderStatus(feed) is { } provider)
        {
            return provider;
        }

        // Not streamed at all, in session or not: the client should say so rather than "closed".
        if (feed.Feed == Feeds.AlpacaIex && instrumentId is { } id && IsOverLiveLimit(feed, id))
        {
            return DataStatus.LiveLimit;
        }

        if (!feed.OpenMarkets.Contains(market))
        {
            return DataStatus.Closed;
        }

        if (asOfMilliseconds is not { } asOf)
        {
            return DataStatus.None;
        }

        // Periodic snapshots are minutes apart by design; the stale rule is for streams.
        return feed.Feed != Feeds.ApinoktamSnapshot && time.GetUtcNow().ToUnixTimeMilliseconds() - asOf > QuoteStaleAfter.TotalMilliseconds
            ? DataStatus.Stale
            : DataStatus.Live;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        metrics.ObserveFeeds(() => states.Values.Select(state => (state.Feed, state.Status, state.HeartbeatAt)));
        using var timer = new PeriodicTimer(PollInterval, time);
        do
        {
            var next = new Dictionary<string, FeedState>(StringComparer.Ordinal);
            foreach (var (feed, markets) in feeds.Active)
            {
                next[feed] = await ReadAsync(feed, markets);
            }

            liveSymbols = await ReadLiveSymbolsAsync();
            var previous = states;
            states = next.ToFrozenDictionary(StringComparer.Ordinal);
            foreach (var state in next.Values.Where(state => !previous.TryGetValue(state.Feed, out var old) || Changed(old, state)))
            {
                subscriptions.Broadcast(LiveMethods.Status, state.ToMessage());
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private bool IsOverLiveLimit(FeedState feed, Guid instrumentId)
    {
        var live = liveSymbols;
        return feed.LiveLimit is { } limit && live.Count >= limit && !live.Contains(instrumentId);
    }

    private static string? ProviderStatus(FeedState feed) => feed.Reason switch
    {
        null or "" => feed.LastSuccessAt is null ? DataStatus.None : null,
        ProviderReasonCodes.BudgetExhausted => DataStatus.BudgetExhausted,
        _ => DataStatus.Failed,
    };

    private static bool Changed(FeedState old, FeedState next) =>
        old.Status != next.Status
        || !old.OpenMarkets.SequenceEqual(next.OpenMarkets)
        || old.Reason != next.Reason
        || old.LastSuccessAt != next.LastSuccessAt
        || old.LiveSymbols != next.LiveSymbols;

    private async Task<FeedState> ReadAsync(string feed, IReadOnlyList<string> markets)
    {
        HashEntry[] fields;
        try
        {
            fields = await redis.GetDatabase().HashGetAllAsync(RedisKeys.FeedStatus(feed));
        }
        catch (Exception exception) when (exception is RedisException or RedisTimeoutException)
        {
            return Disconnected(feed, markets, 0);
        }

        var values = fields.ToDictionary(field => field.Name.ToString(), field => field.Value.ToString());
        var heartbeat = Long(values, FeedStatusFields.HeartbeatAt) ?? 0;
        var status = values.GetValueOrDefault(FeedStatusFields.Status);
        if (time.GetUtcNow().ToUnixTimeMilliseconds() - heartbeat > DisconnectedAfter.TotalMilliseconds || status == DataStatus.Disconnected)
        {
            return Disconnected(feed, markets, heartbeat);
        }

        return new FeedState(
            feed,
            markets,
            status == DataStatus.Closed ? DataStatus.Closed : DataStatus.Live,
            (values.GetValueOrDefault(FeedStatusFields.OpenMarkets) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries),
            heartbeat,
            values.GetValueOrDefault(FeedStatusFields.Reason) is { Length: > 0 } reason ? reason : null,
            Long(values, FeedStatusFields.LastSuccessAt) is > 0 and var success ? success : null,
            Long(values, FeedStatusFields.LastDataAt) is > 0 and var data ? data : null,
            (int?)Long(values, FeedStatusFields.LiveSymbols),
            (int?)Long(values, FeedStatusFields.LiveLimit));
    }

    private async Task<FrozenSet<Guid>> ReadLiveSymbolsAsync()
    {
        if (!feeds.Active.Any(active => active.Feed == Feeds.AlpacaIex))
        {
            return FrozenSet<Guid>.Empty;
        }

        try
        {
            var members = await redis.GetDatabase().SetMembersAsync(RedisKeys.LiveSymbols(Feeds.AlpacaIex));
            return members.Select(m => Guid.TryParse(m.ToString(), out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).ToFrozenSet();
        }
        catch (Exception exception) when (exception is RedisException or RedisTimeoutException)
        {
            return FrozenSet<Guid>.Empty;
        }
    }

    private static FeedState Disconnected(string feed, IReadOnlyList<string> markets, long heartbeat) =>
        new(feed, markets, DataStatus.Disconnected, [], heartbeat, null, null, null, null, null);

    private static long? Long(Dictionary<string, string> values, string field) =>
        long.TryParse(values.GetValueOrDefault(field), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
}

/// <summary>Reason codes the worker writes that the API treats specially (the rest are shown as they are).</summary>
internal static class ProviderReasonCodes
{
    public const string BudgetExhausted = "budget_exhausted";

    /// <summary>The user has spent their own share of provider requests for the last 24 hours.</summary>
    public const string UserQuota = "user_quota";

    /// <summary>All users together have spent the share of provider requests their backfills get in 24 hours.</summary>
    public const string SharedQuota = "shared_quota";
}
