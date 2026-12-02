using System.Globalization;
using Npgsql;
using StackExchange.Redis;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.MarketWorker.Catalog;
using Terminal.MarketWorker.Kafka;

namespace Terminal.MarketWorker.Providers.Apinoktam;

/// <summary>
/// One bulk refresh, shared by every panel: each snapshot becomes the instrument's latest quote in Redis, a point of
/// its sampled price line in PostgreSQL and an event on market.snapshots.v1 (feed apinoktam-snapshot, never a trade).
/// </summary>
internal sealed class SnapshotWriter(
    WorkerCatalog catalog,
    IConnectionMultiplexer redis,
    NpgsqlDataSource dataSource,
    MarketProducer producer,
    ProviderMetrics metrics)
{
    private const string Source = "apinoktam";

    /// <summary>Returns the newest data time among the written snapshots (exchange time, else receive time).</summary>
    public async Task<DateTimeOffset?> WriteAsync(IReadOnlyList<ApinoktamQuote> quotes, DateTimeOffset receivedAt, CancellationToken cancellationToken)
    {
        var symbols = await catalog.ProviderSymbolsAsync(ProviderNames.Apinoktam, cancellationToken);
        var correlationId = Guid.CreateVersion7(receivedAt);
        var sequence = receivedAt.ToUnixTimeMilliseconds() * 1000;
        var snapshots = new List<SnapshotEvent>(quotes.Count);
        foreach (var quote in quotes)
        {
            if (!symbols.TryGetValue(quote.Symbol, out var instrument))
            {
                metrics.CountUnknownSymbol(ProviderNames.Apinoktam);
                continue;
            }

            snapshots.Add(new SnapshotEvent
            {
                EventId = Guid.CreateVersion7(receivedAt),
                InstrumentId = instrument.InstrumentId,
                Source = Source,
                Feed = Feeds.ApinoktamSnapshot,
                ExchangeTime = quote.ExchangeTime,
                ReceivedAt = receivedAt,
                ProviderSequence = sequence,
                Price = quote.Last,
                Bid = quote.Bid,
                Ask = quote.Ask,
                ChangePct = quote.ChangePct,
                CorrelationId = correlationId,
            });
        }

        if (snapshots.Count == 0)
        {
            return null;
        }

        await Task.WhenAll(snapshots.Select(CacheAsync));
        await SaveSamplesAsync(snapshots, cancellationToken);
        await producer.PublishSnapshotsAsync(snapshots, cancellationToken);
        return snapshots.Max(snapshot => snapshot.ExchangeTime ?? snapshot.ReceivedAt);
    }

    private Task<bool> CacheAsync(SnapshotEvent snapshot) => SequencedHash.SetIfNewerAsync(
        redis.GetDatabase(),
        RedisKeys.Quote(snapshot.Feed, snapshot.InstrumentId),
        snapshot.ProviderSequence,
        new HashEntry("bid", Invariant(snapshot.Bid)),
        new HashEntry("ask", Invariant(snapshot.Ask)),
        new HashEntry("last", Invariant(snapshot.Price)),
        new HashEntry("changePct", Invariant(snapshot.ChangePct)),
        new HashEntry("asOf", (snapshot.ExchangeTime ?? snapshot.ReceivedAt).ToUnixTimeMilliseconds()),
        new HashEntry("exchangeTime", snapshot.ExchangeTime?.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) ?? ""),
        new HashEntry("receivedAt", snapshot.ReceivedAt.ToUnixTimeMilliseconds()));

    private async Task SaveSamplesAsync(List<SnapshotEvent> snapshots, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            INSERT INTO market.price_samples (instrument_id, feed, sampled_at, price, exchange_time)
            SELECT unnest($1::uuid[]), $2, $3, unnest($4::numeric[]), unnest($5::timestamptz[])
            ON CONFLICT DO NOTHING
            """);
        command.Parameters.Add(new() { Value = snapshots.Select(s => s.InstrumentId).ToArray() });
        command.Parameters.Add(new() { Value = Feeds.ApinoktamSnapshot });
        command.Parameters.Add(new() { Value = snapshots[0].ReceivedAt });
        command.Parameters.Add(new() { Value = snapshots.Select(s => s.Price).ToArray() });
        command.Parameters.Add(new() { Value = snapshots.Select(s => s.ExchangeTime).ToArray() });
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static string Invariant(decimal? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";
}
