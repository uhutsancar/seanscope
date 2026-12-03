using System.Text.Json;
using Confluent.Kafka;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Terminal.Hosting;
using Terminal.Hosting.Telemetry;
using Terminal.Modules.PaperTrading.Data;

namespace Terminal.Modules.PaperTrading.Messaging;

/// <summary>
/// Account fan-out, the same way as the market fan-out: each API instance reads paper.orders.v1 with a group of its own from
/// the latest offset and signals the account's SignalR group. A repeated event is just a second refetch hint.
/// </summary>
internal sealed partial class AccountFanout(
    IOptions<KafkaOptions> kafka,
    IHubContext<AccountHub> hub,
    PaperMetrics metrics,
    TimeProvider time,
    ILogger<AccountFanout> logger) : BackgroundService
{
    private static readonly TimeSpan PollTimeout = TimeSpan.FromMilliseconds(100);

    private readonly string groupId = KafkaSetup.InstanceGroupId("api-account-fanout");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        await TransientRetry.RunAsync(nameof(AccountFanout), ConsumeAsync, logger, time, stoppingToken);
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        using var consumer = new ConsumerBuilder<string, byte[]>(KafkaSetup.ConsumerConfig(kafka.Value, groupId, AutoOffsetReset.Latest)).Build();
        consumer.Subscribe(PaperTopics.Orders);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (consumer.Consume(PollTimeout) is { } result && Read(result) is { } message)
                {
                    await SignalAsync(result, message, stoppingToken);
                }
            }
        }
        finally
        {
            consumer.Close();
        }
    }

    private async Task SignalAsync(ConsumeResult<string, byte[]> result, OrderEventMessage message, CancellationToken cancellationToken)
    {
        using var activity = MessagingTrace.StartProcess("account fan-out", result);
        await hub.Clients.Group(AccountHub.GroupFor(message.AccountId)).SendAsync(
            AccountHub.ChangedMethod,
            new AccountChanged(message.OrderId, message.EventType, message.Status),
            cancellationToken);
        if (message.EventType is OrderEvents.Filled or OrderEvents.PartiallyFilled)
        {
            metrics.RecordFillToClient(time.GetUtcNow() - message.OccurredAt);
        }
    }

    private OrderEventMessage? Read(ConsumeResult<string, byte[]> result)
    {
        try
        {
            return JsonSerializer.Deserialize(result.Message.Value, PaperJsonContext.Default.OrderEventMessage);
        }
        catch (JsonException exception)
        {
            LogUnreadable(logger, result.TopicPartitionOffset.ToString(), exception);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "account fan-out skipped an unreadable event at {Position}")]
    private static partial void LogUnreadable(ILogger logger, string position, Exception exception);
}
