using System.Text;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Terminal.Hosting;
using Terminal.Modules.Alerts.Data;

namespace Terminal.Modules.Alerts.Messaging;

/// <summary>
/// The paper relay's pattern for alerts.outbox: unpublished rows under FOR UPDATE SKIP LOCKED go to
/// alerts.triggered.v1 keyed by user, then are marked published. A crash in between republishes; the fan-out only
/// shows a toast, so a repeat is a second toast at worst.
/// </summary>
internal sealed class AlertOutboxRelay(
    IServiceScopeFactory scopes,
    IOptions<KafkaOptions> kafka,
    TimeProvider time,
    ILogger<AlertOutboxRelay> logger) : BackgroundService
{
    private const int BatchSize = 100;
    private static readonly TimeSpan IdleDelay = TimeSpan.FromMilliseconds(200);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        await TransientRetry.RunAsync(nameof(AlertOutboxRelay), RunAsync, logger, time, stoppingToken);
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        using var producer = new ProducerBuilder<string, byte[]>(KafkaSetup.ProducerConfig(kafka.Value)).Build();
        while (!stoppingToken.IsCancellationRequested)
        {
            if (await PublishBatchAsync(producer, stoppingToken) < BatchSize)
            {
                await Task.Delay(IdleDelay, time, stoppingToken);
            }
        }
    }

    private async Task<int> PublishBatchAsync(IProducer<string, byte[]> producer, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AlertsDb>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var rows = await db.Outbox
            .FromSql($"SELECT * FROM alerts.outbox WHERE published_at IS NULL ORDER BY created_at LIMIT {BatchSize} FOR UPDATE SKIP LOCKED")
            .AsNoTracking()
            .ToListAsync(cancellationToken);
        if (rows.Count > 0)
        {
            await Task.WhenAll(rows.Select(row => producer.ProduceAsync(
                AlertTopics.Triggered,
                new Message<string, byte[]> { Key = row.AggregateId.ToString(), Value = Encoding.UTF8.GetBytes(row.Payload) },
                cancellationToken)));
            var ids = rows.Select(row => row.Id).ToArray();
            await db.Database.ExecuteSqlAsync($"UPDATE alerts.outbox SET published_at = {time.GetUtcNow()} WHERE id = ANY({ids})", cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return rows.Count;
    }
}
