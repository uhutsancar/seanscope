using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Terminal.Hosting;
using Terminal.Modules.PaperTrading.Data;
using Terminal.Modules.PaperTrading.Orders;

namespace Terminal.Modules.PaperTrading.Jobs;

/// <summary>
/// plan-04 §6: day orders past their session end and gtc orders past 30 days become Expired with their reserve
/// released. Safe to run on several instances at once: each order is taken with SKIP LOCKED and re-checked.
/// </summary>
internal sealed class OrderExpiry(PaperDb db, OrderTermination termination)
{
    private const int BatchSize = 200;

    public async Task<int> RunOnceAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var due = await db.Orders.AsNoTracking()
            .Where(o => (o.Status == OrderStatuses.Open || o.Status == OrderStatuses.PartiallyFilled) && o.ExpiresAt <= now)
            .OrderBy(o => o.ExpiresAt)
            .Take(BatchSize)
            .Select(o => new OrderKey(o.Id, o.AccountId, o.Currency))
            .ToListAsync(cancellationToken);
        var expired = 0;
        foreach (var key in due)
        {
            expired += await termination.ExpireAsync(key, now, cancellationToken) ? 1 : 0;
            db.ChangeTracker.Clear();
        }

        return expired;
    }
}

/// <summary>Idempotency records are kept seven days (plan-04 §1); published outbox and inbox rows the same.</summary>
internal static class Retention
{
    public static async Task PurgeAsync(PaperDb db, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var cutoff = now - Idempotency.Retention;
        await db.IdempotencyRequests.Where(r => r.CreatedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
        await db.Outbox.Where(o => o.PublishedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
        await db.Inbox.Where(i => i.ProcessedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
    }
}

internal sealed class OrderExpiryJob(IServiceScopeFactory scopes, TimeProvider time, ILogger<OrderExpiryJob> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        await TransientRetry.RunAsync(nameof(OrderExpiryJob), RunAsync, logger, time, stoppingToken);
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await using var scope = scopes.CreateAsyncScope();
            var now = time.GetUtcNow();
            await scope.ServiceProvider.GetRequiredService<OrderExpiry>().RunOnceAsync(now, stoppingToken);
            await Retention.PurgeAsync(scope.ServiceProvider.GetRequiredService<PaperDb>(), now, stoppingToken);
        }
    }
}
