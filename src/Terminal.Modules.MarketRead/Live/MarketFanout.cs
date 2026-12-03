using System.Globalization;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.Modules.MarketRead.MarketData;

namespace Terminal.Modules.MarketRead.Live;

/// <summary>
/// Market fan-out. Each API instance reads live quotes and bars with a group of its own
/// (api-fanout-{machine}-{pid}-{instance}, latest offset) and forwards only what its own connections watch. Quotes come
/// from market.quotes.live.v1, already conflated to one per instrument every 250 ms by the worker, and go out as they
/// arrive. Open bars are conflated here per symbol and interval to one every 250 ms; bar closes and revisions skip the
/// window and go out at once.
/// </summary>
internal sealed class MarketFanout(
    IOptions<KafkaOptions> kafka,
    LiveSubscriptions subscriptions,
    FeedStatusMonitor feeds,
    InstrumentDirectory directory,
    IConnectionMultiplexer redis,
    MarketReadMetrics metrics,
    TimeProvider time,
    ILogger<MarketFanout> logger) : BackgroundService
{
    public static readonly TimeSpan ConflationWindow = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan PollTimeout = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan PreviousCloseTtl = TimeSpan.FromMinutes(1);

    private readonly string groupId = KafkaSetup.InstanceGroupId("api-fanout");
    private readonly Dictionary<string, BarEvent> pendingBars = [];
    private readonly Dictionary<Guid, (decimal? Close, DateTimeOffset At)> previousCloses = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        await TransientRetry.RunAsync(nameof(MarketFanout), ConsumeAsync, logger, time, stoppingToken);
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        // A restarted run starts at the latest offset; clients learn of the gap through resync.
        pendingBars.Clear();
        using var consumer = new ConsumerBuilder<string, byte[]>(KafkaSetup.ConsumerConfig(kafka.Value, groupId, AutoOffsetReset.Latest)).Build();
        consumer.Subscribe([MarketTopics.QuotesLive, MarketTopics.Bars, MarketTopics.Snapshots]);
        var lastFlush = time.GetUtcNow();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (consumer.Consume(PollTimeout) is { } result)
                {
                    metrics.RecordFanoutConsumed(result.Topic);
                    await RouteAsync(result, stoppingToken);
                }

                if (time.GetUtcNow() - lastFlush >= ConflationWindow)
                {
                    FlushBars();
                    lastFlush = time.GetUtcNow();
                }
            }
        }
        finally
        {
            consumer.Close();
        }
    }

    private async Task RouteAsync(ConsumeResult<string, byte[]> result, CancellationToken cancellationToken)
    {
        // The key is the instrument id: an unwatched instrument is skipped without parsing the payload.
        if (!Guid.TryParse(result.Message.Key, out var instrumentId) || !subscriptions.IsWatched(instrumentId))
        {
            return;
        }

        if (result.Topic == MarketTopics.Snapshots)
        {
            RouteSnapshot(result);
            return;
        }

        if (result.Topic == MarketTopics.QuotesLive)
        {
            var quote = JsonSerializer.Deserialize(result.Message.Value, MarketJsonContext.Default.MarketEvent);
            var key = quote is null ? null : LiveChannels.QuoteGroup(quote.Feed, quote.InstrumentId);
            if (key is not null && subscriptions.HasMembers(key))
            {
                var instruments = await directory.GetAsync(cancellationToken);
                var market = instruments.TryGetValue(quote!.InstrumentId, out var instrument) ? instrument.Market : "";
                subscriptions.Publish(key, LiveMethods.Quote, await ToMessageAsync(quote, market), quote.ReceivedAt.ToUnixTimeMilliseconds());
            }

            return;
        }

        var bar = JsonSerializer.Deserialize(result.Message.Value, MarketJsonContext.Default.BarEvent);
        // Raw provider bars are input for the worker's applier; the stored result follows as a normal bar event.
        if (bar is null || bar.Source == BarSources.ProviderRaw || !subscriptions.HasMembers(LiveChannels.BarGroup(bar.Feed, bar.InstrumentId, bar.Interval)))
        {
            return;
        }

        var barKey = LiveChannels.BarGroup(bar.Feed, bar.InstrumentId, bar.Interval);
        if (bar.IsFinal || bar.EventType == MarketEventType.BarRevised)
        {
            if (pendingBars.TryGetValue(barKey, out var waiting) && waiting.BucketStart <= bar.BucketStart)
            {
                pendingBars.Remove(barKey);
            }

            var method = bar.EventType == MarketEventType.BarRevised ? LiveMethods.BarRevised : LiveMethods.Bar;
            subscriptions.Publish(barKey, method, ToMessage(bar));
            return;
        }

        pendingBars[barKey] = bar;
    }

    /// <summary>A snapshot refresh happens minutes apart: it goes out at once, priced and timed as the provider sent it.</summary>
    private void RouteSnapshot(ConsumeResult<string, byte[]> result)
    {
        var snapshot = JsonSerializer.Deserialize(result.Message.Value, MarketJsonContext.Default.SnapshotEvent);
        if (snapshot is null)
        {
            return;
        }

        var key = LiveChannels.QuoteGroup(snapshot.Feed, snapshot.InstrumentId);
        var asOf = (snapshot.ExchangeTime ?? snapshot.ReceivedAt).ToUnixTimeMilliseconds();
        subscriptions.Publish(key, LiveMethods.Quote, new QuoteMessage(
            snapshot.InstrumentId,
            snapshot.Feed,
            Text(snapshot.Bid),
            Text(snapshot.Ask),
            Text(snapshot.Price),
            Text(snapshot.ChangePct),
            asOf,
            feeds.StatusFor(Markets.Bist, asOf, snapshot.InstrumentId),
            snapshot.ProviderSequence));
    }

    private void FlushBars()
    {
        foreach (var (key, bar) in pendingBars)
        {
            subscriptions.Publish(key, LiveMethods.Bar, ToMessage(bar));
        }

        pendingBars.Clear();
    }

    private async Task<QuoteMessage> ToMessageAsync(MarketEvent quote, string market)
    {
        var last = quote.Price ?? ((quote.Bid ?? 0) + (quote.Ask ?? 0)) / 2;
        var previous = await PreviousCloseAsync(quote);
        var change = previous is > 0 ? Math.Round((last - previous.Value) / previous.Value * 100, 2) : (decimal?)null;
        var asOf = quote.ExchangeTime.ToUnixTimeMilliseconds();
        return new QuoteMessage(
            quote.InstrumentId,
            quote.Feed,
            Text(quote.Bid),
            Text(quote.Ask),
            Text(last),
            Text(change),
            asOf,
            feeds.StatusFor(market, asOf, quote.InstrumentId),
            quote.ProviderSequence);
    }

    private async Task<decimal?> PreviousCloseAsync(MarketEvent quote)
    {
        var now = time.GetUtcNow();
        if (previousCloses.TryGetValue(quote.InstrumentId, out var cached) && now - cached.At < PreviousCloseTtl)
        {
            return cached.Close;
        }

        var value = await redis.GetDatabase().StringGetAsync(RedisKeys.PreviousClose(quote.Feed, quote.InstrumentId));
        var close = decimal.TryParse(value.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) ? parsed : (decimal?)null;
        previousCloses[quote.InstrumentId] = (close, now);
        return close;
    }

    internal static BarMessage ToMessage(BarEvent bar) => new(
        bar.InstrumentId,
        bar.Feed,
        bar.Interval,
        bar.BucketStart.ToUnixTimeSeconds(),
        Text(bar.Open)!,
        Text(bar.High)!,
        Text(bar.Low)!,
        Text(bar.Close)!,
        Text(bar.Volume)!,
        bar.IsFinal,
        bar.Revision,
        bar.Seq);

    internal static string? Text(decimal? value) => value?.ToString(CultureInfo.InvariantCulture);
}
