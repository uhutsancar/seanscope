using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Terminal.Hosting;
using Terminal.Modules.Alerts.Data;

namespace Terminal.Modules.Alerts.Jobs;

/// <summary>
/// Published outbox rows, inbox rows and the alert_events trigger log are kept seven days, as in the paper module.
/// Nothing reads them later: a redelivery that old cannot happen, and an alert keeps its own last trigger time.
/// </summary>
internal static class AlertRetention
{
    public static readonly TimeSpan Period = TimeSpan.FromDays(7);

    public static async Task PurgeAsync(AlertsDb db, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var cutoff = now - Period;
        await db.Outbox.Where(o => o.PublishedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
        await db.Inbox.Where(i => i.ProcessedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
        await db.Events.Where(e => e.TriggeredAt < cutoff).ExecuteDeleteAsync(cancellationToken);
    }
}

internal sealed class AlertRetentionJob(IServiceScopeFactory scopes, TimeProvider time, ILogger<AlertRetentionJob> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        await TransientRetry.RunAsync(nameof(AlertRetentionJob), RunAsync, logger, time, stoppingToken);
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await using var scope = scopes.CreateAsyncScope();
            await AlertRetention.PurgeAsync(scope.ServiceProvider.GetRequiredService<AlertsDb>(), time.GetUtcNow(), stoppingToken);
        }
    }
}
