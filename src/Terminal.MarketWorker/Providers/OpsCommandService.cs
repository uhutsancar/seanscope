using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Options;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.MarketWorker.Providers.Alpaca;
using Terminal.MarketWorker.Providers.Apinoktam;

namespace Terminal.MarketWorker.Providers;

/// <summary>
/// Refresh and backfill commands from the API (ops.commands.v1). Workers of one budget scope share
/// the consumer group ops-commands-{scope}, so each command runs on one of them; a command of another scope, or one
/// older than two minutes, is dropped rather than spending budget late or in the wrong place.
/// </summary>
internal sealed partial class OpsCommandService(
    IOptions<KafkaOptions> kafka,
    IOptions<MarketModeOptions> mode,
    ApinoktamRefresher refresher,
    AlpacaBackfill backfill,
    TimeProvider time,
    ILogger<OpsCommandService> logger) : BackgroundService
{
    public static readonly TimeSpan MaxCommandAge = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan PollTimeout = TimeSpan.FromMilliseconds(200);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        await TransientRetry.RunAsync(nameof(OpsCommandService), ConsumeAsync, logger, time, stoppingToken);
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        using var consumer = new ConsumerBuilder<string, byte[]>(KafkaSetup.ConsumerConfig(kafka.Value, $"ops-commands-{mode.Value.BudgetScope}", AutoOffsetReset.Earliest)).Build();
        consumer.Subscribe(OpsTopics.Commands);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (consumer.Consume(PollTimeout) is not { } result)
                {
                    continue;
                }

                await HandleAsync(result, stoppingToken);
                consumer.StoreOffset(result);
                consumer.CommitThroughRebalance(logger);
            }
        }
        finally
        {
            consumer.Close();
        }
    }

    private async Task HandleAsync(ConsumeResult<string, byte[]> result, CancellationToken cancellationToken)
    {
        OpsCommand? command;
        try
        {
            command = JsonSerializer.Deserialize(result.Message.Value, OpsJsonContext.Default.OpsCommand);
        }
        catch (JsonException exception)
        {
            LogUnreadable(logger, result.Offset.Value, exception.Message);
            return;
        }

        if (command is null || command.Scope != mode.Value.BudgetScope || time.GetUtcNow() - command.RequestedAt > MaxCommandAge)
        {
            LogDropped(logger, command?.CommandId ?? Guid.Empty);
            return;
        }

        switch (command.Kind)
        {
            case OpsCommandKind.ApinoktamRefresh:
                var refreshed = await refresher.RefreshAsync(cancellationToken);
                LogRefresh(logger, command.CommandId, refreshed);
                break;
            case OpsCommandKind.AlpacaBackfill when command.Backfill is { } request:
                await backfill.RunAsync(request, command.RequestedBy, command.CommandId, cancellationToken);
                break;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "command {CommandId}: apinoktam refresh {Result}")]
    private static partial void LogRefresh(ILogger logger, Guid commandId, RefreshResult result);

    [LoggerMessage(Level = LogLevel.Warning, Message = "command {CommandId} dropped: empty, of another scope or older than two minutes")]
    private static partial void LogDropped(ILogger logger, Guid commandId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "ops.commands.v1 offset {Offset} unreadable: {Error}")]
    private static partial void LogUnreadable(ILogger logger, long offset, string error);
}
