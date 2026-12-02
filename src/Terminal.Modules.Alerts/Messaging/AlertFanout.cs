using System.Text.Json;
using Confluent.Kafka;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Terminal.Contracts.Identity;
using Terminal.Hosting;

namespace Terminal.Modules.Alerts.Messaging;

/// <summary>/hubs/alerts: each connection joins only its own user:{userId} group; clients cannot join groups.</summary>
[Authorize]
internal sealed class AlertHub : Hub
{
    public const string TriggeredMethod = "alertTriggered";

    public static string GroupFor(Guid userId) => $"user:{userId}";

    public override async Task OnConnectedAsync()
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupFor(Context.User!.GetUserId()), Context.ConnectionAborted);
        await base.OnConnectedAsync();
    }
}

/// <summary>Each API instance reads alerts.triggered.v1 with a group of its own from the latest offset (plan-03 fan-out).</summary>
internal sealed partial class AlertFanout(
    IOptions<KafkaOptions> kafka,
    IHubContext<AlertHub> hub,
    TimeProvider time,
    ILogger<AlertFanout> logger) : BackgroundService
{
    private static readonly TimeSpan PollTimeout = TimeSpan.FromMilliseconds(100);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        await TransientRetry.RunAsync(nameof(AlertFanout), ConsumeAsync, logger, time, stoppingToken);
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        var groupId = $"api-alert-fanout-{Environment.MachineName}-{Environment.ProcessId}";
        using var consumer = new ConsumerBuilder<string, byte[]>(KafkaSetup.ConsumerConfig(kafka.Value, groupId, AutoOffsetReset.Latest)).Build();
        consumer.Subscribe(AlertTopics.Triggered);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (consumer.Consume(PollTimeout) is { } result && Read(result) is { } message)
                {
                    await hub.Clients.Group(AlertHub.GroupFor(message.UserId)).SendAsync(AlertHub.TriggeredMethod, AlertNotice.From(message), stoppingToken);
                }
            }
        }
        finally
        {
            consumer.Close();
        }
    }

    private AlertTriggeredMessage? Read(ConsumeResult<string, byte[]> result)
    {
        try
        {
            return JsonSerializer.Deserialize(result.Message.Value, AlertJsonContext.Default.AlertTriggeredMessage);
        }
        catch (JsonException exception)
        {
            LogUnreadable(logger, result.TopicPartitionOffset.ToString(), exception);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "alert fan-out skipped an unreadable event at {Position}")]
    private static partial void LogUnreadable(ILogger logger, string position, Exception exception);
}
