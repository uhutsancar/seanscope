using Microsoft.Extensions.Diagnostics.HealthChecks;
using Terminal.Contracts.Market;
using Terminal.Hosting.Health;
using Terminal.MarketWorker.Bars;
using Terminal.MarketWorker.Catalog;
using Terminal.MarketWorker.Feed;
using Terminal.MarketWorker.Kafka;
using Terminal.MarketWorker.Providers;
using Terminal.MarketWorker.Quotes;
using Terminal.MarketWorker.Synthetic;

namespace Terminal.MarketWorker;

public static class WorkerSetup
{
    public static IServiceCollection AddMarketWorker(this IServiceCollection services)
    {
        services.AddOptions<SyntheticOptions>().BindConfiguration(SyntheticOptions.Section).ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<BarBuilderOptions>().BindConfiguration(BarBuilderOptions.Section).ValidateDataAnnotations().ValidateOnStart();

        services.AddSingleton<MarketState>();
        services.AddSingleton<WorkerCatalog>();
        services.AddSingleton<BarRepository>();
        services.AddSingleton<BarStateCache>();
        services.AddSingleton<BarFlusher>();
        services.AddSingleton<QuoteConflator>();
        services.AddSingleton<MarketProducer>();
        services.AddSingleton<SyntheticTicker>();
        services.AddSingleton<SyntheticAdapter>();
        services.AddSingleton<IHistoricalBarSource>(provider => provider.GetRequiredService<SyntheticAdapter>());
        services.AddSingleton<ILiveTradeSource>(provider => provider.GetRequiredService<SyntheticAdapter>());
        services.AddSingleton<ILiveQuoteSource>(provider => provider.GetRequiredService<SyntheticAdapter>());
        services.AddSingleton<IBarCommitGate, OpenCommitGate>();

        // Registration order is start order: the bootstrap finishes (catalogue, backfill) before anything consumes.
        services.AddHostedService<MarketBootstrap>();
        services.AddHostedService<FeedProducerService>();
        services.AddHostedService<LiveQuotePublisher>();
        services.AddHostedService<BarBuilderService>();
        services.AddHostedService<QuoteCacheService>();
        services.AddHostedService<FeedHeartbeatService>();

        services.AddProviders();
        services.AddHealthChecks().AddCheck<ProductionHealthCheck>("market-production", tags: [HealthEndpoints.ReadyTag]);
        return services;
    }
}

/// <summary>The worker is ready only while it keeps producing during an open session.</summary>
internal sealed class ProductionHealthCheck(MarketState state, TimeProvider time) : IHealthCheck
{
    private static readonly TimeSpan MaxSilence = TimeSpan.FromSeconds(30);

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken)
    {
        if (!state.Ready.IsCompletedSuccessfully)
        {
            return HealthCheckResult.Unhealthy("The catalogue and history are still loading.");
        }

        var market = await state.Ready;
        var now = time.GetUtcNow();
        if (!market.Simulated.Any(instrument => instrument.Calendar.IsOpen(now)))
        {
            return HealthCheckResult.Healthy("No synthetic market is open.");
        }

        var silence = now - (state.LastProducedAt ?? DateTimeOffset.MinValue);
        return silence <= MaxSilence
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy($"Nothing produced for {silence.TotalSeconds:F0} s during an open session.");
    }
}
