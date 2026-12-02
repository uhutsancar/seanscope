using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Terminal.Contracts;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.Modules.MarketRead.Live;

namespace Terminal.Modules.MarketRead.MarketData;

/// <summary>{ bars, nextBefore, feed, asOfSeq }: bars oldest first; nextBefore is the cursor for the page before.</summary>
public sealed record BarPage(IReadOnlyList<BarMessage> Bars, string? NextBefore, string Feed, long AsOfSeq);

/// <summary>
/// Concurrent identical page requests share one database query (single-flight), and the number of bar queries
/// running at once is capped, so a burst of charts opening cannot swamp PostgreSQL.
/// </summary>
internal sealed class BarPageGate(IServiceScopeFactory scopes, IConnectionMultiplexer redis, MarketReadMetrics metrics) : IDisposable
{
    private const int MaxConcurrentQueries = 8;
    private readonly ConcurrentDictionary<string, Lazy<Task<BarPage>>> inFlight = new();
    private readonly SemaphoreSlim slots = new(MaxConcurrentQueries);

    public Task<BarPage> GetAsync(Guid instrumentId, string feed, string interval, DateTimeOffset? before, int limit)
    {
        var key = string.Join('|', instrumentId, feed, interval, before?.ToUnixTimeSeconds(), limit);
        var created = false;
        var page = inFlight.GetOrAdd(key, _ =>
        {
            created = true;
            return new Lazy<Task<BarPage>>(() => LoadAsync(key, instrumentId, feed, interval, before, limit));
        });
        metrics.RecordBarPage(shared: !created);
        return page.Value;
    }

    public void Dispose() => slots.Dispose();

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

/// <summary>GET /api/bars?instrumentId=&amp;interval=&amp;before=&amp;limit= (plan-03 §4).</summary>
internal static class BarEndpoints
{
    private const int DefaultLimit = 500;
    private const int MaxLimit = 1000;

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

        var instruments = await directory.GetAsync(cancellationToken);
        if (instrumentId is not { } id || !instruments.TryGetValue(id, out var instrument))
        {
            return Invalid("instrumentId", "Bilinmeyen enstrüman.");
        }

        var cursor = before is { } seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds) : (DateTimeOffset?)null;
        return TypedResults.Ok(await gate.GetAsync(id, feeds.For(instrument.Market), interval!, cursor, take).WaitAsync(cancellationToken));
    }

    private static ValidationProblem Invalid(string field, string message) => TypedResults.ValidationProblem(
        new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] },
        title: message,
        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = ErrorCodes.ValidationFailed });
}
