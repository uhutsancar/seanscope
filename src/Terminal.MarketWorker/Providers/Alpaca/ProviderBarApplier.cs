using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Options;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.MarketWorker.Bars;
using Terminal.MarketWorker.Kafka;

namespace Terminal.MarketWorker.Providers.Alpaca;

/// <summary>
/// plan-00 §7: Alpaca's official bars (raw provider bars on market.bars.v1) replace the provisional trade-built bar
/// instead of adding to it: the stored 1m (or 1d) bar takes the provider's values with source=provider and the next
/// revision, the derived intraday buckets are recomputed, and the result goes back out for the API to push.
/// </summary>
internal sealed partial class ProviderBarApplier(
    IOptions<KafkaOptions> kafka,
    IOptions<MarketModeOptions> mode,
    BarRepository repository,
    MarketProducer producer,
    TimeProvider time,
    ILogger<ProviderBarApplier> logger) : BackgroundService
{
    private const int MaxBatch = 1000;
    private static readonly TimeSpan PollTimeout = TimeSpan.FromMilliseconds(200);
    private static readonly MarketCalendar Us = MarketCalendar.For(Markets.Us, alwaysOpen: false);
    private long lastSeq;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!mode.Value.Uses(ProviderNames.Alpaca))
        {
            return;
        }

        await Task.Yield();
        await TransientRetry.RunAsync(nameof(ProviderBarApplier), ConsumeAsync, logger, time, stoppingToken);
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        using var consumer = new ConsumerBuilder<string, byte[]>(KafkaSetup.ConsumerConfig(kafka.Value, $"provider-bars-{mode.Value.BudgetScope}", AutoOffsetReset.Latest)).Build();
        consumer.Subscribe(MarketTopics.Bars);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var processed = 0;
                while (processed < MaxBatch && consumer.Consume(processed == 0 ? PollTimeout : TimeSpan.Zero) is { } result)
                {
                    // Most of the topic is the worker's own bar output; only raw provider bars are applied.
                    if (Read(result) is { Source: BarSources.ProviderRaw } raw)
                    {
                        await ApplyAsync(raw, stoppingToken);
                    }

                    consumer.StoreOffset(result);
                    processed++;
                }

                if (processed > 0)
                {
                    consumer.CommitThroughRebalance(logger);
                }
            }
        }
        finally
        {
            consumer.Close();
        }
    }

    internal async Task ApplyAsync(BarEvent raw, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var seq = NextSeq(now);
        var isFinal = raw.Interval != BarIntervals.OneDay || Us.SessionEnd(raw.SessionDate) <= now;
        var row = new ProviderBarRow(raw.BucketStart, raw.SessionDate, raw.Open, raw.High, raw.Low, raw.Close, raw.Volume, raw.TradeCount, isFinal);
        var stored = await repository.UpsertProviderBarsAsync(raw.InstrumentId, raw.Feed, raw.Interval, [row], seq, now, cancellationToken);
        if (stored.Count == 0)
        {
            return;
        }

        var events = new List<BarEvent> { Event(raw, raw.Interval, stored[0], BarSources.Provider, now) };
        if (raw.Interval == BarIntervals.OneMinute)
        {
            foreach (var interval in BarBuckets.DerivedFor(raw.Feed))
            {
                var bucket = BarBuckets.For(interval, raw.BucketStart, Us);
                if (await repository.RecomputeDerivedAsync(raw.InstrumentId, raw.Feed, interval, bucket, now, cancellationToken) is { } derived)
                {
                    events.Add(Event(raw, interval, derived with { Seq = NextSeq(now) }, BarSources.Derived, now));
                }
            }
        }

        await producer.PublishBarsAsync(events, cancellationToken);
    }

    private long NextSeq(DateTimeOffset now) => lastSeq = Math.Max(lastSeq + 1, now.ToUnixTimeMilliseconds() * 1000);

    private BarEvent? Read(ConsumeResult<string, byte[]> result)
    {
        try
        {
            return JsonSerializer.Deserialize(result.Message.Value, MarketJsonContext.Default.BarEvent);
        }
        catch (JsonException exception)
        {
            LogUnreadable(logger, result.Offset.Value, exception.Message);
            return null;
        }
    }

    private static BarEvent Event(BarEvent raw, string interval, StoredBar stored, string source, DateTimeOffset now) => new()
    {
        EventId = Guid.CreateVersion7(now),
        EventType = stored.Revision > 0 ? MarketEventType.BarRevised : MarketEventType.Bar,
        InstrumentId = raw.InstrumentId,
        Feed = raw.Feed,
        Interval = interval,
        BucketStart = stored.BucketStart,
        Open = stored.Open,
        High = stored.High,
        Low = stored.Low,
        Close = stored.Close,
        Volume = stored.Volume,
        TradeCount = stored.TradeCount,
        Revision = stored.Revision,
        Source = source,
        SessionDate = stored.SessionDate,
        IsFinal = stored.IsFinal,
        Seq = stored.Seq,
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "market.bars.v1 offset {Offset} unreadable: {Error}")]
    private static partial void LogUnreadable(ILogger logger, long offset, string error);
}
