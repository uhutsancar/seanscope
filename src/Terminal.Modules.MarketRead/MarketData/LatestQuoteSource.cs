using System.Globalization;
using StackExchange.Redis;
using Terminal.Contracts.Market;
using Terminal.Hosting;

namespace Terminal.Modules.MarketRead.MarketData;

/// <summary>
/// Reads quote:{feed}:{id} from the worker's cache. Redis being down reads as "no quote", so a market order is
/// refused with no_fresh_quote rather than priced from a guess.
/// </summary>
internal sealed class LatestQuoteSource(IConnectionMultiplexer redis, InstrumentDirectory directory, MarketFeeds feeds, MarketReadMetrics metrics) : ILatestQuoteSource
{
    public async Task<LatestQuote?> GetAsync(Guid instrumentId, CancellationToken cancellationToken)
    {
        var instruments = await directory.GetAsync(cancellationToken);
        if (!instruments.TryGetValue(instrumentId, out var instrument))
        {
            return null;
        }

        var feed = feeds.For(instrument.Market);
        HashEntry[] fields;
        try
        {
            fields = await redis.GetDatabase().HashGetAllAsync(RedisKeys.Quote(feed, instrumentId)).WaitAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is RedisException or RedisTimeoutException)
        {
            return null;
        }

        metrics.RecordCacheLookup("quote", hit: fields.Length > 0);
        var values = fields.ToDictionary(field => field.Name.ToString(), field => field.Value.ToString());
        return Decimal(values, "bid") is { } bid
            && Decimal(values, "ask") is { } ask
            && long.TryParse(values.GetValueOrDefault("asOf"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var asOf)
            ? new LatestQuote(instrumentId, feed, bid, ask, DateTimeOffset.FromUnixTimeMilliseconds(asOf))
            : null;
    }

    private static decimal? Decimal(Dictionary<string, string> values, string field) =>
        decimal.TryParse(values.GetValueOrDefault(field), NumberStyles.Number, CultureInfo.InvariantCulture, out var value) && value > 0
            ? value
            : null;
}
