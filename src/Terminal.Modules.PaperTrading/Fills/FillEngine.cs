using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Terminal.Contracts.Market;
using Terminal.Hosting;

namespace Terminal.Modules.PaperTrading.Fills;

/// <summary>
/// Consumer group paper-fill-engine on market.quotes.v1. The topic is keyed by instrument, so one instrument's quotes
/// are handled in order by one consumer. Offsets move only after every fill transaction of the batch has committed.
/// </summary>
internal sealed partial class FillEngine(
    IOptions<KafkaOptions> kafka,
    IOptions<FillEngineOptions> options,
    FillProcessor processor,
    TimeProvider time,
    ILogger<FillEngine> logger) : BackgroundService
{
    private const int MaxBatch = 500;
    private static readonly TimeSpan PollTimeout = TimeSpan.FromMilliseconds(100);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        await Task.Yield();
        await TransientRetry.RunAsync(nameof(FillEngine), ConsumeAsync, logger, time, stoppingToken);
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        // A new group starts at the newest quote: older ones are past the five-second fill window anyway.
        var config = KafkaSetup.ConsumerConfig(kafka.Value, options.Value.GroupId, AutoOffsetReset.Latest);
        using var consumer = new ConsumerBuilder<string, byte[]>(config).Build();
        using var policy = new ConsumerPolicy(FillProcessor.Consumer, kafka.Value, time, logger);
        consumer.Subscribe(MarketTopics.Quotes);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunBatchAsync(consumer, policy, stoppingToken);
            }
        }
        finally
        {
            consumer.Close();
        }
    }

    private async Task RunBatchAsync(IConsumer<string, byte[]> consumer, ConsumerPolicy policy, CancellationToken cancellationToken)
    {
        var batch = new List<(ConsumeResult<string, byte[]> Result, MarketEvent? Quote)>();
        while (batch.Count < MaxBatch && consumer.Consume(batch.Count == 0 ? PollTimeout : TimeSpan.Zero) is { } result)
        {
            batch.Add((result, Read(result)));
        }

        if (batch.Count == 0)
        {
            return;
        }

        var now = time.GetUtcNow();
        var usable = new HashSet<Guid>();
        foreach (var (_, quote) in batch)
        {
            if (quote is not null && FillEligibility.IsUsable(quote, now))
            {
                usable.Add(quote.InstrumentId);
            }
        }

        var active = await processor.InstrumentsWithOpenOrdersAsync([.. usable], cancellationToken);
        foreach (var (result, quote) in batch)
        {
            await policy.HandleAsync(consumer, result, (_, ct) => ApplyAsync(quote, active, ct), cancellationToken);
            consumer.StoreOffset(result);
        }

        consumer.CommitThroughRebalance(logger);
    }

    private async Task ApplyAsync(MarketEvent? quote, HashSet<Guid> active, CancellationToken cancellationToken)
    {
        if (quote is null)
        {
            throw new PermanentMessageException("unreadable quote");
        }

        if (active.Contains(quote.InstrumentId))
        {
            await processor.ProcessAsync(quote, cancellationToken);
        }
    }

    private MarketEvent? Read(ConsumeResult<string, byte[]> result)
    {
        try
        {
            return JsonSerializer.Deserialize(result.Message.Value, MarketJsonContext.Default.MarketEvent);
        }
        catch (JsonException exception)
        {
            // Dead-lettered by the policy once the batch reaches it, so the rest of the batch still fills.
            LogUnreadable(logger, result.TopicPartitionOffset.ToString(), exception);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "fill engine could not read the quote at {Position}")]
    private static partial void LogUnreadable(ILogger logger, string position, Exception exception);
}
