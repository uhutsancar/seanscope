using System.Diagnostics.Metrics;
using Confluent.Kafka;
using Microsoft.Extensions.Options;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.MarketWorker.Kafka;
using Terminal.MarketWorker.Synthetic;

namespace Terminal.MarketWorker.Bars;

/// <summary>
/// Test seam between a durable batch and its offset commit. Answering false holds the commit back (the offsets stay
/// stored and go out with a later commit), which is how a test reproduces a crash after the writes.
/// </summary>
internal interface IBarCommitGate
{
    ValueTask<bool> ShouldCommitAsync(CancellationToken cancellationToken);
}

internal sealed class OpenCommitGate : IBarCommitGate
{
    public ValueTask<bool> ShouldCommitAsync(CancellationToken cancellationToken) => ValueTask.FromResult(true);
}

/// <summary>
/// Bar builder (consumer group bar-builder on market.trades.v1). Partition ownership makes it the single
/// writer of each instrument's bars. An instrument's state is loaded from Redis the first time one of its trades
/// arrives on a newly assigned partition, and dropped when the partition is revoked.
/// </summary>
internal sealed class BarBuilderService(
    IOptions<KafkaOptions> kafka,
    IOptions<BarBuilderOptions> options,
    MarketState state,
    BarStateCache cache,
    BarFlusher flusher,
    IBarCommitGate gate,
    TimeProvider time,
    IMeterFactory meters,
    ILogger<BarBuilderService> logger) : BackgroundService
{
    public const string GroupId = "bar-builder";
    private const int MaxBatch = 1000;
    private static readonly TimeSpan PollTimeout = TimeSpan.FromMilliseconds(100);

    private readonly Dictionary<(string Feed, Guid InstrumentId), InstrumentBars> instruments = [];
    private DateTimeOffset batchEventTime;
    private readonly Counter<long> lateDropped = meters.Create("Terminal.MarketWorker").CreateCounter<long>("bars.late_trades_dropped");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var market = await state.Ready.WaitAsync(stoppingToken);
        await TransientRetry.RunAsync(nameof(BarBuilderService), token => ConsumeAsync(market, token), logger, time, stoppingToken);
    }

    private async Task ConsumeAsync(SyntheticMarket market, CancellationToken stoppingToken)
    {
        // A failed run's memory may be ahead of the committed offsets: drop it, replay from Kafka and reload from
        // Redis, exactly as after a crash. The seen-trade sets keep the replay from counting volume twice.
        instruments.Clear();
        using var consumer = new ConsumerBuilder<string, byte[]>(KafkaSetup.ConsumerConfig(kafka.Value, GroupId, AutoOffsetReset.Earliest))
            .SetPartitionsRevokedHandler((_, revoked) => Forget(revoked.Select(p => p.Partition.Value)))
            .SetPartitionsLostHandler((_, lost) => Forget(lost.Select(p => p.Partition.Value)))
            .Build();
        using var policy = new ConsumerPolicy(GroupId, kafka.Value, time, logger);
        consumer.Subscribe(MarketTopics.Trades);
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
        var processed = 0;
        batchEventTime = DateTimeOffset.MinValue;
        while (processed < MaxBatch && consumer.Consume(processed == 0 ? PollTimeout : TimeSpan.Zero) is { } result)
        {
            await policy.HandleAsync(consumer, result, (message, ct) => HandleAsync(message, market), cancellationToken);
            consumer.StoreOffset(result);
            processed++;
        }

        var now = time.GetUtcNow();
        // Replaying a backlog (after a Redis outage or a takeover) must not close minutes on the wall clock
        // while their trades are still on the topic; until caught up, bars close on the trades' own time.
        var closeAt = processed == 0 || IsCaughtUp(consumer) ? now : batchEventTime;
        foreach (var bars in instruments.Values)
        {
            bars.Pending.AddRange(bars.Engine.Expire(closeAt));
        }

        foreach (var bars in instruments.Values.Where(b => b.Pending.Count > 0 || b.OpenDirty).ToList())
        {
            await flusher.FlushAsync(bars, now, cancellationToken);
        }

        if (processed > 0 && await gate.ShouldCommitAsync(cancellationToken))
        {
            // A commit refused by a rebalance must not rebuild the consumer: that drops every instrument's state,
            // replays the backlog and makes this member rejoin, which rebalances the group again.
            consumer.CommitThroughRebalance(logger);
        }
    }

    // A Redis failure while loading an instrument's state is retried by the policy before the trade is applied.
    private async Task HandleAsync(ConsumeResult<string, byte[]> result, SyntheticMarket market)
    {
        var (trade, error) = MarketMessages.Read(result, MarketEventType.Trade);
        if (trade is null)
        {
            throw new PermanentMessageException(error ?? "unreadable trade");
        }

        if (!market.TryGet(trade.InstrumentId, out var instrument))
        {
            throw new PermanentMessageException(MarketMessages.UnknownInstrument(trade.InstrumentId));
        }

        var bars = await GetBarsAsync(trade.Feed, instrument, result.Partition.Value);
        if (trade.ReceivedAt > batchEventTime)
        {
            batchEventTime = trade.ReceivedAt;
        }

        var droppedBefore = bars.Engine.LateDropped;
        var applied = bars.Engine.Apply(new TradeTick(trade.ProviderTradeId!, trade.ExchangeTime, trade.ReceivedAt, trade.Price!.Value, trade.Quantity!.Value));
        bars.Pending.AddRange(applied.Changes);
        if (applied.AcceptedInto is { } bucket)
        {
            bars.NewlySeen.Add((bucket.Start, trade.ProviderTradeId!));
        }

        if (bars.Engine.LateDropped > droppedBefore)
        {
            lateDropped.Add(1);
        }
    }

    private async Task<InstrumentBars> GetBarsAsync(string feed, SimulatedInstrument instrument, int partition)
    {
        var key = (feed, instrument.Instrument.InstrumentId);
        if (!instruments.TryGetValue(key, out var bars))
        {
            bars = new InstrumentBars(feed, key.InstrumentId, instrument.Calendar, options.Value.LateWindow);
            var (slots, lastSeq) = await cache.LoadAsync(feed, key.InstrumentId, instrument.Calendar);
            bars.Engine.Restore(slots);
            bars.LastSeq = lastSeq;
            instruments[key] = bars;
        }

        bars.Partition = partition;
        return bars;
    }

    private static bool IsCaughtUp(IConsumer<string, byte[]> consumer)
    {
        foreach (var partition in consumer.Assignment)
        {
            var high = consumer.GetWatermarkOffsets(partition).High;
            var position = consumer.Position(partition);
            if (high != Offset.Unset && position != Offset.Unset && position < high)
            {
                return false;
            }
        }

        return true;
    }

    // Uncommitted work for these partitions is simply dropped: the next owner replays it from the committed offset.
    private void Forget(IEnumerable<int> partitions)
    {
        var gone = partitions.ToHashSet();
        foreach (var key in instruments.Where(pair => gone.Contains(pair.Value.Partition)).Select(pair => pair.Key).ToList())
        {
            instruments.Remove(key);
        }
    }
}
