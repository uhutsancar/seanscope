using System.Globalization;
using Confluent.Kafka;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.MarketWorker.Bars;
using Terminal.MarketWorker.Kafka;
using Terminal.MarketWorker.Synthetic;

namespace Terminal.MarketWorker.Quotes;

/// <summary>
/// plan-03 §3 last-quote cache (consumer group quote-cache): the newest quote per instrument goes to
/// quote:{feed}:{id} through the sequence-checked Lua write, with the day's change against the previous close.
/// </summary>
internal sealed class QuoteCacheService(
    IOptions<KafkaOptions> kafka,
    IConnectionMultiplexer redis,
    BarRepository repository,
    MarketState state,
    TimeProvider time,
    ILogger<QuoteCacheService> logger) : BackgroundService
{
    public const string GroupId = "quote-cache";
    private const int MaxBatch = 2000;
    private const int PercentDecimals = 2;
    private static readonly TimeSpan PollTimeout = TimeSpan.FromMilliseconds(100);

    private readonly Dictionary<Guid, (DateOnly Session, decimal PreviousClose)> previousCloses = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var market = await state.Ready.WaitAsync(stoppingToken);
        await TransientRetry.RunAsync(nameof(QuoteCacheService), token => ConsumeAsync(market, token), logger, time, stoppingToken);
    }

    private async Task ConsumeAsync(SyntheticMarket market, CancellationToken stoppingToken)
    {
        using var consumer = new ConsumerBuilder<string, byte[]>(KafkaSetup.ConsumerConfig(kafka.Value, GroupId, AutoOffsetReset.Latest)).Build();
        using var policy = new ConsumerPolicy(GroupId, kafka.Value, time, logger);
        consumer.Subscribe(MarketTopics.Quotes);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunBatchAsync(consumer, policy, market, stoppingToken);
            }
        }
        finally
        {
            consumer.Close();
        }
    }

    private async Task RunBatchAsync(IConsumer<string, byte[]> consumer, ConsumerPolicy policy, SyntheticMarket market, CancellationToken cancellationToken)
    {
        var latest = new Dictionary<Guid, MarketEvent>();
        var processed = 0;
        while (processed < MaxBatch && consumer.Consume(processed == 0 ? PollTimeout : TimeSpan.Zero) is { } result)
        {
            await policy.HandleAsync(consumer, result, (message, _) => Collect(message, market, latest), cancellationToken);
            consumer.StoreOffset(result);
            processed++;
        }

        foreach (var quote in latest.Values)
        {
            await WriteAsync(quote, market[quote.InstrumentId], cancellationToken);
        }

        if (processed > 0)
        {
            consumer.CommitThroughRebalance(logger);
        }
    }

    private static Task Collect(ConsumeResult<string, byte[]> result, SyntheticMarket market, Dictionary<Guid, MarketEvent> latest)
    {
        var (quote, error) = MarketMessages.Read(result, MarketEventType.Quote);
        if (quote is null)
        {
            throw new PermanentMessageException(error ?? "unreadable quote");
        }

        if (!market.TryGet(quote.InstrumentId, out _))
        {
            throw new PermanentMessageException(MarketMessages.UnknownInstrument(quote.InstrumentId));
        }

        if (!latest.TryGetValue(quote.InstrumentId, out var known) || known.ProviderSequence < quote.ProviderSequence)
        {
            latest[quote.InstrumentId] = quote;
        }

        return Task.CompletedTask;
    }

    private async Task WriteAsync(MarketEvent quote, SimulatedInstrument instrument, CancellationToken cancellationToken)
    {
        var last = quote.Price ?? ((quote.Bid!.Value + quote.Ask!.Value) / 2);
        var previous = await PreviousCloseAsync(quote, instrument, cancellationToken);
        var change = previous > 0 ? Math.Round((last - previous) / previous * 100, PercentDecimals) : 0;
        await SequencedHash.SetIfNewerAsync(
            redis.GetDatabase(),
            RedisKeys.Quote(quote.Feed, quote.InstrumentId),
            quote.ProviderSequence,
            new HashEntry("bid", Invariant(quote.Bid)),
            new HashEntry("bidSize", Invariant(quote.BidSize)),
            new HashEntry("ask", Invariant(quote.Ask)),
            new HashEntry("askSize", Invariant(quote.AskSize)),
            new HashEntry("last", Invariant(last)),
            new HashEntry("changePct", Invariant(change)),
            new HashEntry("asOf", quote.ExchangeTime.ToUnixTimeMilliseconds()));
    }

    /// <summary>The previous session's close, reloaded when the market's session date rolls over.</summary>
    private async Task<decimal> PreviousCloseAsync(MarketEvent quote, SimulatedInstrument instrument, CancellationToken cancellationToken)
    {
        var session = instrument.Calendar.SessionDate(quote.ExchangeTime);
        if (previousCloses.TryGetValue(quote.InstrumentId, out var cached) && cached.Session == session)
        {
            return cached.PreviousClose;
        }

        var close = await repository.PreviousSessionCloseAsync(quote.InstrumentId, quote.Feed, session, cancellationToken)
            ?? instrument.Instrument.ReferencePrice;
        previousCloses[quote.InstrumentId] = (session, close);
        await redis.GetDatabase().StringSetAsync(RedisKeys.PreviousClose(quote.Feed, quote.InstrumentId), Invariant(close));
        return close;
    }

    private static string Invariant(decimal? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";
}
