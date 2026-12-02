using System.Text;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Terminal.Hosting;
using Terminal.Hosting.Telemetry;
using Terminal.Modules.PaperTrading.Data;

namespace Terminal.Modules.PaperTrading.Messaging;

/// <summary>
/// plan-04 §4: unpublished outbox rows, 100 at a time under FOR UPDATE SKIP LOCKED (so several API instances share
/// the work), go to paper.orders.v1 keyed by account (acks=all, idempotent producer), then are marked published.
/// A crash between the two republishes the batch; consumers are protected by their inbox.
/// </summary>
internal sealed class OutboxRelay(
    IServiceScopeFactory scopes,
    IOptions<KafkaOptions> kafka,
    PaperMetrics metrics,
    TimeProvider time,
    ILogger<OutboxRelay> logger) : BackgroundService
{
    public const int BatchSize = 100;
    private static readonly TimeSpan IdleDelay = TimeSpan.FromMilliseconds(200);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        await TransientRetry.RunAsync(nameof(OutboxRelay), RunAsync, logger, time, stoppingToken);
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
        var db = scope.ServiceProvider.GetRequiredService<PaperDb>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var rows = await db.Outbox
            .FromSql($"SELECT * FROM paper.outbox WHERE published_at IS NULL ORDER BY created_at LIMIT {BatchSize} FOR UPDATE SKIP LOCKED")
            .AsNoTracking()
            .ToListAsync(cancellationToken);
        var now = time.GetUtcNow();
        metrics.RecordOutboxAge(rows.Count == 0 ? TimeSpan.Zero : now - rows[0].CreatedAt);
        if (rows.Count > 0)
        {
            // With idempotence on, the producer keeps send order per partition, so one account's events stay in order.
            await Task.WhenAll(rows.Select(row => PublishAsync(producer, row, cancellationToken)));
            var ids = rows.Select(row => row.Id).ToArray();
            await db.Database.ExecuteSqlAsync($"UPDATE paper.outbox SET published_at = {now} WHERE id = ANY({ids})", cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return rows.Count;
    }

    private static async Task PublishAsync(IProducer<string, byte[]> producer, OutboxMessage row, CancellationToken cancellationToken)
    {
        using var activity = MessagingTrace.StartPublish(PaperTopics.Orders, row.TraceParent);
        var message = new Message<string, byte[]>
        {
            Key = row.AggregateId.ToString(),
            Value = Encoding.UTF8.GetBytes(row.Payload),
            Headers = MessagingTrace.HeadersFor(activity),
        };
        await producer.ProduceAsync(PaperTopics.Orders, message, cancellationToken);
    }
}
