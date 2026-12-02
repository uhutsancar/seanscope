using StackExchange.Redis;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.MarketWorker.Kafka;
using Terminal.MarketWorker.Synthetic;

namespace Terminal.MarketWorker.Feed;

/// <summary>Pumps the adapter's live trades and quotes into market.trades.v1 and market.quotes.v1.</summary>
internal sealed class FeedProducerService(
    ILiveTradeSource trades,
    ILiveQuoteSource quotes,
    MarketState state,
    MarketProducer producer) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var market = await state.Ready.WaitAsync(stoppingToken);
        var instruments = market.Simulated.Select(instrument => instrument.Instrument).ToList();
        if (instruments.Count == 0)
        {
            return;
        }

        await Task.WhenAll(
            PumpAsync(trades.StreamTradesAsync(instruments, stoppingToken), MarketTopics.Trades, stoppingToken),
            PumpAsync(quotes.StreamQuotesAsync(instruments, stoppingToken), MarketTopics.Quotes, stoppingToken));
    }

    private async Task PumpAsync(IAsyncEnumerable<MarketEvent> events, string topic, CancellationToken cancellationToken)
    {
        await foreach (var marketEvent in events.WithCancellation(cancellationToken))
        {
            producer.Enqueue(topic, marketEvent);
        }
    }
}

/// <summary>
/// plan-03 §5: every 5 s the feed's status goes to feed-status:{feed}. The API reads it to tell clients whether data
/// is live, stale, disconnected or the session is closed.
/// </summary>
internal sealed class FeedHeartbeatService(IConnectionMultiplexer redis, MarketState state, TimeProvider time, ILogger<FeedHeartbeatService> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var market = await state.Ready.WaitAsync(stoppingToken);
        var calendars = market.Simulated.Select(i => i.Calendar).DistinctBy(c => c.Market).ToList();
        if (calendars.Count == 0)
        {
            return;
        }

        await TransientRetry.RunAsync(nameof(FeedHeartbeatService), token => BeatAsync(calendars, token), logger, time, stoppingToken);
    }

    private async Task BeatAsync(List<MarketCalendar> calendars, CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            var now = time.GetUtcNow();
            var open = calendars.Where(c => c.IsOpen(now)).Select(c => c.Market).ToList();
            await redis.GetDatabase().HashSetAsync(RedisKeys.FeedStatus(Feeds.Synthetic),
            [
                new HashEntry("status", open.Count > 0 ? "live" : "closed"),
                new HashEntry("heartbeatAt", now.ToUnixTimeMilliseconds()),
                new HashEntry("lastProducedAt", state.LastProducedAt?.ToUnixTimeMilliseconds() ?? 0),
                new HashEntry("openMarkets", string.Join(',', open)),
            ]);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
