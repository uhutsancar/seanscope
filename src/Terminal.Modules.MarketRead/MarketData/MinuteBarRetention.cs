using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Terminal.Contracts.Market;
using Terminal.Hosting;

namespace Terminal.Modules.MarketRead.MarketData;

public sealed class BarRetentionOptions
{
    public const string Section = "Bars";

    /// <summary>
    /// Days of 1m bars kept; older ones are deleted once a day. The 5m, 15m, 1h and 1d bars are kept whole, so a chart
    /// of an old range still has them. 0 keeps every 1m bar.
    /// </summary>
    [Range(0, 36_500)]
    public int MinuteRetentionDays { get; init; } = 90;
}

/// <summary>
/// Deletes 1m bars older than the cutoff, one instrument and a small batch at a time, so the primary key leads every
/// delete and no statement holds many locks or a long transaction. Safe on several instances at once.
/// </summary>
internal sealed class MinuteBarRetention(MarketReadDb db)
{
    internal const int BatchSize = 5_000;

    public async Task<int> RunOnceAsync(DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        var instruments = await db.Instruments.AsNoTracking().Select(i => i.Id).ToListAsync(cancellationToken);
        var deleted = 0;
        foreach (var instrumentId in instruments)
        {
            int batch;
            do
            {
                batch = await db.Bars
                    .Where(b => b.InstrumentId == instrumentId && b.Interval == BarIntervals.OneMinute && b.BucketStart < cutoff)
                    .OrderBy(b => b.BucketStart)
                    .Take(BatchSize)
                    .ExecuteDeleteAsync(cancellationToken);
                deleted += batch;
            }
            while (batch == BatchSize);
        }

        return deleted;
    }
}

internal sealed partial class MinuteBarRetentionJob(
    IServiceScopeFactory scopes,
    IOptions<BarRetentionOptions> options,
    TimeProvider time,
    ILogger<MinuteBarRetentionJob> logger) : BackgroundService
{
    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.MinuteRetentionDays == 0)
        {
            return;
        }

        await Task.Yield();
        await TransientRetry.RunAsync(nameof(MinuteBarRetentionJob), RunAsync, logger, time, stoppingToken);
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        // Not at start: a restart loop must not turn into a delete loop, and startup stays light.
        await Task.Delay(FirstRunDelay, time, stoppingToken);
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            await using var scope = scopes.CreateAsyncScope();
            var cutoff = time.GetUtcNow() - TimeSpan.FromDays(options.Value.MinuteRetentionDays);
            var deleted = await scope.ServiceProvider.GetRequiredService<MinuteBarRetention>().RunOnceAsync(cutoff, stoppingToken);
            LogDeleted(deleted, cutoff);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Count} 1m bars older than {Cutoff}")]
    private partial void LogDeleted(int count, DateTimeOffset cutoff);
}
