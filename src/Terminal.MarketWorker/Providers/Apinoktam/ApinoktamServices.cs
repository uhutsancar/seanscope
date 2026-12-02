using Microsoft.Extensions.Options;
using StackExchange.Redis;
using Terminal.Contracts.Market;
using Terminal.Hosting;

namespace Terminal.MarketWorker.Providers.Apinoktam;

/// <summary>plan-05 §3: off by default; when switched on it refreshes no more often than every five minutes.</summary>
internal sealed class ApinoktamPolling(
    ApinoktamRefresher refresher,
    IOptions<ApinoktamOptions> options,
    IOptions<MarketModeOptions> mode,
    TimeProvider time,
    ILogger<ApinoktamPolling> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.AutoPolling || !mode.Value.Uses(ProviderNames.Apinoktam))
        {
            return;
        }

        await TransientRetry.RunAsync(nameof(ApinoktamPolling), PollAsync, logger, time, stoppingToken);
    }

    private async Task PollAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.PollInterval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await refresher.RefreshAsync(stoppingToken);
        }
    }
}

/// <summary>
/// Every 5 s the apinoktam state (from the local database only) goes to feed-status:apinoktam-snapshot, the same
/// heartbeat key the API reads for every feed: whether BIST is in session, the provider's own status and reason,
/// when the last request succeeded and how new its data was.
/// </summary>
internal sealed class ApinoktamStatusService(
    ProviderStateStore states,
    IConnectionMultiplexer redis,
    IOptions<MarketModeOptions> mode,
    TimeProvider time,
    ILogger<ApinoktamStatusService> logger) : BackgroundService
{
    private static readonly MarketCalendar Bist = MarketCalendar.For(Markets.Bist, alwaysOpen: false);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!mode.Value.Uses(ProviderNames.Apinoktam))
        {
            return;
        }

        await TransientRetry.RunAsync(nameof(ApinoktamStatusService), BeatAsync, logger, time, stoppingToken);
    }

    private async Task BeatAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(FeedStatusFields.HeartbeatInterval, time);
        do
        {
            var state = await states.GetAsync(ProviderNames.Apinoktam, stoppingToken);
            var remaining = await states.BudgetRemainingAsync(ProviderNames.Apinoktam, stoppingToken);
            var now = time.GetUtcNow();
            var status = remaining is <= 0 ? ProviderStatuses.BudgetExhausted : state.Status;
            await redis.GetDatabase().HashSetAsync(RedisKeys.FeedStatus(Feeds.ApinoktamSnapshot),
            [
                new HashEntry(FeedStatusFields.Status, Bist.IsOpen(now) ? "live" : "closed"),
                new HashEntry(FeedStatusFields.HeartbeatAt, now.ToUnixTimeMilliseconds()),
                new HashEntry(FeedStatusFields.OpenMarkets, Bist.IsOpen(now) ? Markets.Bist : ""),
                new HashEntry(FeedStatusFields.Provider, status),
                new HashEntry(FeedStatusFields.Reason, remaining is <= 0 ? ProviderReasons.BudgetExhausted : state.Reason ?? ""),
                new HashEntry(FeedStatusFields.LastSuccessAt, state.LastSuccessAt?.ToUnixTimeMilliseconds() ?? 0),
                new HashEntry(FeedStatusFields.LastDataAt, state.LastDataAt?.ToUnixTimeMilliseconds() ?? 0),
            ]);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
