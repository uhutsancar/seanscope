using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;
using Terminal.Contracts;
using Terminal.Hosting;
using Terminal.Modules.MarketRead.Live;

namespace Terminal.Modules.MarketRead.MarketData;

internal sealed record LastClose(Guid InstrumentId, decimal Close, DateTimeOffset BucketStart, long Seq);

/// <summary>
/// GET /api/quotes?ids=… (plan-03 §4): up to 200 instruments in one Redis round trip. When Redis is down or has no
/// quote yet, the last closed one-minute bar from PostgreSQL stands in, and the status says how old it is.
/// </summary>
internal static class QuoteEndpoints
{
    private const int MaxIds = 200;

    public static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/api/quotes", GetAsync).RequireAuthorization();

    private static async Task<IResult> GetAsync(
        string? ids,
        InstrumentDirectory directory,
        FeedStatusMonitor feeds,
        MarketFeeds selection,
        IConnectionMultiplexer redis,
        MarketReadDb db,
        CancellationToken cancellationToken)
    {
        var parsed = (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parsed.Length > MaxIds)
        {
            return Invalid($"En fazla {MaxIds} enstrüman istenebilir.");
        }

        var requested = new List<Guid>(parsed.Length);
        foreach (var value in parsed)
        {
            if (!Guid.TryParse(value, out var id))
            {
                return Invalid("ids virgülle ayrılmış enstrüman kimlikleri olmalı.");
            }

            requested.Add(id);
        }

        var instruments = await directory.GetAsync(cancellationToken);
        var known = requested.Distinct().Where(instruments.ContainsKey).ToList();
        var feedOf = known.ToDictionary(id => id, id => selection.For(instruments[id].Market));
        var quotes = await ReadRedisAsync(redis, feedOf);
        var fallbacks = new Dictionary<Guid, LastClose>();
        foreach (var group in known.Where(id => !quotes.ContainsKey(id)).GroupBy(id => feedOf[id]))
        {
            foreach (var (id, close) in await LastClosesAsync(db, group.Key, group.ToList(), cancellationToken))
            {
                fallbacks[id] = close;
            }
        }

        return TypedResults.Ok(known.Select(id =>
        {
            var market = instruments[id].Market;
            return quotes.TryGetValue(id, out var quote)
                ? FromRedis(id, feedOf[id], quote, market, feeds)
                : FromBar(id, feedOf[id], fallbacks.GetValueOrDefault(id), market, feeds);
        }).ToList());
    }

    private static async Task<Dictionary<Guid, Dictionary<string, string>>> ReadRedisAsync(IConnectionMultiplexer redis, Dictionary<Guid, string> feedOf)
    {
        var ids = feedOf.Keys.ToList();
        var database = redis.GetDatabase();
        try
        {
            // Issued together, StackExchange.Redis pipelines these on one connection.
            var reads = ids.Select(id => database.HashGetAllAsync(RedisKeys.Quote(feedOf[id], id))).ToList();
            var results = await Task.WhenAll(reads);
            return ids.Zip(results)
                .Where(pair => pair.Second.Length > 0)
                .ToDictionary(pair => pair.First, pair => pair.Second.ToDictionary(e => e.Name.ToString(), e => e.Value.ToString()));
        }
        catch (Exception exception) when (exception is RedisException or RedisTimeoutException)
        {
            return [];
        }
    }

    private static async Task<Dictionary<Guid, LastClose>> LastClosesAsync(MarketReadDb db, string feed, List<Guid> ids, CancellationToken cancellationToken)
    {
        var rows = await db.Database.SqlQuery<LastClose>($"""
            SELECT DISTINCT ON (instrument_id) instrument_id, close, bucket_start, seq
            FROM market.bars
            WHERE feed = {feed} AND interval = '1m' AND is_final AND instrument_id = ANY({ids.ToArray()})
            ORDER BY instrument_id, bucket_start DESC
            """).ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.InstrumentId);
    }

    private static QuoteMessage FromRedis(Guid id, string feed, Dictionary<string, string> fields, string market, FeedStatusMonitor feeds)
    {
        long? asOf = long.TryParse(fields.GetValueOrDefault("asOf"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var at) ? at : null;
        var seq = long.TryParse(fields.GetValueOrDefault(SequencedHash.SeqField), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? s : 0;
        return new QuoteMessage(
            id,
            feed,
            fields.GetValueOrDefault("bid"),
            fields.GetValueOrDefault("ask"),
            fields.GetValueOrDefault("last"),
            fields.GetValueOrDefault("changePct"),
            asOf,
            feeds.StatusFor(market, asOf, id),
            seq);
    }

    private static QuoteMessage FromBar(Guid id, string feed, LastClose? bar, string market, FeedStatusMonitor feeds)
    {
        var asOf = bar?.BucketStart.AddMinutes(1).ToUnixTimeMilliseconds();
        return new QuoteMessage(id, feed, null, null, MarketFanout.Text(bar?.Close), null, asOf, feeds.StatusFor(market, asOf, id), bar?.Seq ?? 0);
    }

    private static ValidationProblem Invalid(string message) => TypedResults.ValidationProblem(
        new Dictionary<string, string[]>(StringComparer.Ordinal) { ["ids"] = [message] },
        title: message,
        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = ErrorCodes.ValidationFailed });
}
