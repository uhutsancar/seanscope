using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Terminal.Contracts;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.Modules.MarketRead.Live;

namespace Terminal.Modules.MarketRead.MarketData;

/// <summary>{ bars, nextBefore, feed, asOfSeq }: bars oldest first; nextBefore is the cursor for the page before.</summary>
public sealed record BarPage(IReadOnlyList<BarMessage> Bars, string? NextBefore, string Feed, long AsOfSeq);

/// <summary>A bar page and whether it can never change again (so it may be cached).</summary>
internal sealed record BarPageResult(BarPage Page, bool Settled);

/// <summary>
/// Concurrent identical page requests share one database query (single-flight), and the number of bar queries
/// running at once is capped, so a burst of charts opening cannot swamp PostgreSQL. Settled history pages are also
/// kept in a small bounded memory cache.
/// </summary>
internal sealed class BarPageGate(IServiceScopeFactory scopes, IConnectionMultiplexer redis, MarketReadMetrics metrics, TimeProvider time) : IDisposable
{
    private const int MaxConcurrentQueries = 8;
    private const int CachedPages = 2_000;
    private static readonly TimeSpan CacheIdle = TimeSpan.FromMinutes(30);

    // Only the bar builder writes this feed's history. Provider feeds can have old ranges backfilled or replaced by
    // official bars later, so their pages are never treated as settled.
    private static readonly HashSet<string> SettledHistoryFeeds = [Feeds.Synthetic];

    private readonly ConcurrentDictionary<string, Lazy<Task<BarPage>>> inFlight = new();
    private readonly SemaphoreSlim slots = new(MaxConcurrentQueries);
    private readonly MemoryCache settledPages = new(new MemoryCacheOptions { SizeLimit = CachedPages });

    public async Task<BarPageResult> GetAsync(Guid instrumentId, string feed, string interval, DateTimeOffset? before, int limit)
    {
        var key = string.Join('|', instrumentId, feed, interval, before?.ToUnixTimeSeconds(), limit);
        var settled = IsSettled(feed, interval, before);
        if (settled && settledPages.TryGetValue(key, out BarPage? cached) && cached is not null)
        {
            metrics.RecordBarPage(BarPageSource.Cached);
            return new BarPageResult(cached, Settled: true);
        }

        var page = await LoadSharedAsync(key, instrumentId, feed, interval, before, limit);
        if (settled)
        {
            settledPages.Set(key, page, new MemoryCacheEntryOptions { Size = 1, SlidingExpiration = CacheIdle });
        }

        return new BarPageResult(page, settled);
    }

    public void Dispose()
    {
        slots.Dispose();
        settledPages.Dispose();
    }

    /// <summary>
    /// A history page (before a cursor) is settled once every bucket it can hold has ended and its late window has
    /// passed: no trade can revise those bars or add a missing one any more. The newest page holds the open bar.
    /// </summary>
    private bool IsSettled(string feed, string interval, DateTimeOffset? before) =>
        before is { } cursor
        && SettledHistoryFeeds.Contains(feed)
        && cursor + BarIntervals.MaxSpan(interval) + BarIntervals.DefaultLateWindow <= time.GetUtcNow();

    private Task<BarPage> LoadSharedAsync(string key, Guid instrumentId, string feed, string interval, DateTimeOffset? before, int limit)
    {
        var created = false;
        var page = inFlight.GetOrAdd(key, _ =>
        {
            created = true;
            return new Lazy<Task<BarPage>>(() => LoadAsync(key, instrumentId, feed, interval, before, limit));
        });
        metrics.RecordBarPage(created ? BarPageSource.Loaded : BarPageSource.Shared);
        return page.Value;
    }

    private async Task<BarPage> LoadAsync(string key, Guid instrumentId, string feed, string interval, DateTimeOffset? before, int limit)
    {
        await slots.WaitAsync();
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MarketReadDb>();
            var newestFirst = await db.Bars.AsNoTracking()
                .Where(b => b.InstrumentId == instrumentId && b.Feed == feed && b.Interval == interval)
                .Where(b => before == null || b.BucketStart < before)
                .OrderByDescending(b => b.BucketStart)
                .Take(limit)
                .ToListAsync();
            var bars = newestFirst.AsEnumerable().Reverse().Select(ToMessage).ToList();
            var nextBefore = newestFirst.Count == limit ? newestFirst[^1].BucketStart.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) : null;
            if (before is null)
            {
                await AppendOpenBarAsync(bars, instrumentId, feed, interval);
            }

            return new BarPage(bars, nextBefore, feed, bars.Count == 0 ? 0 : bars.Max(b => b.Seq));
        }
        finally
        {
            slots.Release();
            inFlight.TryRemove(key, out _);
        }
    }

    /// <summary>The newest page carries the still-open bar from Redis (isFinal=false), unless the database is newer.</summary>
    private async Task AppendOpenBarAsync(List<BarMessage> bars, Guid instrumentId, string feed, string interval)
    {
        RedisValue json;
        try
        {
            json = await redis.GetDatabase().HashGetAsync(RedisKeys.OpenBar(feed, instrumentId, interval), "json");
        }
        catch (Exception exception) when (exception is RedisException or RedisTimeoutException)
        {
            return;
        }

        metrics.RecordCacheLookup("open_bar", hit: !json.IsNullOrEmpty);
        if (json.IsNullOrEmpty || JsonSerializer.Deserialize((string)json!, MarketJsonContext.Default.BarEvent) is not { } open)
        {
            return;
        }

        var live = MarketFanout.ToMessage(open);
        var last = bars.Count == 0 ? null : bars[^1];
        if (last is null || live.Time > last.Time)
        {
            bars.Add(live);
        }
        else if (live.Time == last.Time && live.Seq > last.Seq)
        {
            bars[^1] = live;
        }
    }

    private static BarMessage ToMessage(Bar bar) => new(
        bar.InstrumentId,
        bar.Feed,
        bar.Interval,
        bar.BucketStart.ToUnixTimeSeconds(),
        MarketFanout.Text(bar.Open)!,
        MarketFanout.Text(bar.High)!,
        MarketFanout.Text(bar.Low)!,
        MarketFanout.Text(bar.Close)!,
        MarketFanout.Text(bar.Volume)!,
        bar.IsFinal,
        bar.Revision,
        bar.Seq);
}

/// <summary>GET /api/bars?instrumentId=&amp;interval=&amp;before=&amp;limit=.</summary>
internal static class BarEndpoints
{
    private const int DefaultLimit = 500;
    private const int MaxLimit = 1000;
    private const string SettledCacheControl = "private, max-age=86400";
    private static readonly long MinCursor = DateTimeOffset.MinValue.ToUnixTimeSeconds();

    // A cursor comes from nextBefore, a bar that already started. One far in the future would overflow the settled
    // check (cursor + span + late window past year 9999) and answer 500; it would also be a latest page under a
    // cache key of its own. A day of slack covers clock skew between the browser and the server.
    private static readonly TimeSpan MaxCursorLead = TimeSpan.FromDays(1);

    public static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/api/bars", GetAsync).RequireAuthorization();

    private static async Task<IResult> GetAsync(
        Guid? instrumentId,
        string? interval,
        long? before,
        int? limit,
        InstrumentDirectory directory,
        MarketFeeds feeds,
        BarPageGate gate,
        TimeProvider time,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var take = limit ?? DefaultLimit;
        if (take is < 1 or > MaxLimit)
        {
            return Invalid("limit", $"limit 1 ile {MaxLimit} arasında olmalı.");
        }

        if (!BarIntervals.IsValid(interval))
        {
            return Invalid("interval", "interval 1m, 5m, 15m, 1h ya da 1d olmalı.");
        }

        if (before is { } requested && (requested < MinCursor || requested > (time.GetUtcNow() + MaxCursorLead).ToUnixTimeSeconds()))
        {
            return Invalid("before", "before geçerli bir Unix zamanı (saniye) olmalı.");
        }

        var instruments = await directory.GetAsync(cancellationToken);
        if (instrumentId is not { } id || !instruments.TryGetValue(id, out var instrument))
        {
            return Invalid("instrumentId", "Bilinmeyen enstrüman.");
        }

        var cursor = before is { } seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds) : (DateTimeOffset?)null;
        var result = await gate.GetAsync(id, feeds.For(instrument.Market), interval!, cursor, take).WaitAsync(cancellationToken);
        // A settled history page never changes, so the browser may keep it; anything that can still change is not stored.
        context.Response.Headers.CacheControl = result.Settled ? SettledCacheControl : "no-store";
        return TypedResults.Ok(result.Page);
    }

    private static ValidationProblem Invalid(string field, string message) => TypedResults.ValidationProblem(
        new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] },
        title: message,
        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = ErrorCodes.ValidationFailed });
}
