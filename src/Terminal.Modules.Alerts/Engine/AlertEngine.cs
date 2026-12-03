using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Terminal.Contracts.Market;
using Terminal.Hosting;

namespace Terminal.Modules.Alerts.Engine;

public sealed class AlertEngineOptions
{
    public const string Section = "Alerts:Engine";

    public bool Enabled { get; set; } = true;
    public string GroupId { get; set; } = AlertTrigger.Consumer;
}

/// <summary>
/// Consumer group alerts-engine on market.quotes.v1 and market.snapshots.v1 (both keyed by instrument, so one
/// instrument's prices arrive in order at one engine). Snapshots are the only prices of a market served by
/// apinoktam: paper orders never fill on them, but an alert only asks whether a price crossed a line, which a
/// snapshot answers as well as a quote. The book is reloaded from PostgreSQL whenever partitions are assigned and
/// topped up with changed alerts every few seconds. Offsets are committed only after a batch's transactions have
/// committed.
/// </summary>
internal sealed partial class AlertEngine(
    IOptions<KafkaOptions> kafka,
    IOptions<AlertEngineOptions> options,
    AlertStore store,
    AlertTrigger trigger,
    TimeProvider time,
    ILogger<AlertEngine> logger) : BackgroundService
{
    private const int MaxBatch = 500;
    private static readonly TimeSpan PollTimeout = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(2);

    // Rows committed just before a refresh may carry an earlier updated_at; re-reading them is harmless.
    private static readonly TimeSpan RefreshOverlap = TimeSpan.FromSeconds(5);

    private readonly AlertBook book = new();
    private readonly List<AlertState> candidates = [];
    private volatile bool reloadPending = true;
    private DateTimeOffset refreshedAt;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        await Task.Yield();
        await TransientRetry.RunAsync(nameof(AlertEngine), ConsumeAsync, logger, time, stoppingToken);
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        reloadPending = true;
        var config = KafkaSetup.ConsumerConfig(kafka.Value, options.Value.GroupId, AutoOffsetReset.Latest);
        using var consumer = new ConsumerBuilder<string, byte[]>(config)
            .SetPartitionsAssignedHandler((_, _) => reloadPending = true)
            .Build();
        using var policy = new ConsumerPolicy(AlertTrigger.Consumer, kafka.Value, time, logger);
        consumer.Subscribe([MarketTopics.Quotes, MarketTopics.Snapshots]);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await RefreshBookAsync(stoppingToken);
                await RunBatchAsync(consumer, policy, stoppingToken);
            }
        }
        finally
        {
            consumer.Close();
        }
    }

    private async Task RefreshBookAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        if (reloadPending)
        {
            reloadPending = false;
            book.Reset(await store.LoadActiveAsync(cancellationToken));
            refreshedAt = now;
            LogLoaded(logger, book.Count);
        }
        else if (now - refreshedAt >= RefreshInterval)
        {
            foreach (var alert in await store.LoadChangedSinceAsync(refreshedAt - RefreshOverlap, cancellationToken))
            {
                book.Upsert(alert);
            }

            refreshedAt = now;
        }
    }

    private async Task RunBatchAsync(IConsumer<string, byte[]> consumer, ConsumerPolicy policy, CancellationToken cancellationToken)
    {
        var handled = 0;
        while (handled < MaxBatch && consumer.Consume(handled == 0 ? PollTimeout : TimeSpan.Zero) is { } result)
        {
            await policy.HandleAsync(consumer, result, HandleAsync, cancellationToken);
            consumer.StoreOffset(result);
            handled++;
        }

        if (handled > 0)
        {
            consumer.CommitThroughRebalance(logger);
        }
    }

    private async Task HandleAsync(ConsumeResult<string, byte[]> result, CancellationToken cancellationToken)
    {
        var quote = ReadPrice(result);
        var price = quote.Price ?? throw new PermanentMessageException("quote without a price");
        book.Candidates(quote.InstrumentId, price, candidates);
        foreach (var alert in candidates)
        {
            if (alert.Feed == quote.Feed && CrossingRules.Evaluate(alert, price, quote.At).Changes(alert))
            {
                var stored = await trigger.ApplyAsync(alert.Id, quote.EventId, price, quote.At, cancellationToken);
                if (stored is null)
                {
                    book.Remove(alert.Id);
                }
                else
                {
                    book.Upsert(stored);
                }
            }
        }

        book.RecordPrice(quote.InstrumentId, price);
    }

    private static WatchedPrice ReadPrice(ConsumeResult<string, byte[]> result)
    {
        if (result.Topic == MarketTopics.Snapshots)
        {
            var snapshot = JsonSerializer.Deserialize(result.Message.Value, MarketJsonContext.Default.SnapshotEvent)
                ?? throw new PermanentMessageException("empty snapshot");
            return new WatchedPrice(snapshot.EventId, snapshot.InstrumentId, snapshot.Feed,
                PriceOf(snapshot.Bid, snapshot.Ask, snapshot.Price), snapshot.ExchangeTime ?? snapshot.ReceivedAt);
        }

        var quote = JsonSerializer.Deserialize(result.Message.Value, MarketJsonContext.Default.MarketEvent)
            ?? throw new PermanentMessageException("empty quote");
        return new WatchedPrice(quote.EventId, quote.InstrumentId, quote.Feed, PriceOf(quote), quote.ExchangeTime);
    }

    /// <summary>Alerts watch the mid price; a one-sided quote uses its only side.</summary>
    public static decimal? PriceOf(MarketEvent quote) => PriceOf(quote.Bid, quote.Ask, quote.Price);

    /// <summary>The price an alert compares with its threshold; the API records a new alert's side by the same rule.</summary>
    public static decimal? PriceOf(decimal? bid, decimal? ask, decimal? last) => (bid, ask) switch
    {
        ({ } b, { } a) => (b + a) / 2,
        ({ } b, null) => b,
        (null, { } a) => a,
        _ => last,
    };

    private readonly record struct WatchedPrice(Guid EventId, Guid InstrumentId, string Feed, decimal? Price, DateTimeOffset At);

    [LoggerMessage(Level = LogLevel.Information, Message = "alerts engine loaded {Count} active alert(s)")]
    private static partial void LogLoaded(ILogger logger, int count);
}
