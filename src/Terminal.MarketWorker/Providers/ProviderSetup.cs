using Microsoft.Extensions.Options;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.MarketWorker.Providers.Alpaca;
using Terminal.MarketWorker.Providers.Apinoktam;

namespace Terminal.MarketWorker.Providers;

/// <summary>
/// Real providers (plan-05). Everything is registered; each background service checks Market:Mode and the market's
/// provider and stays idle when its provider is not selected. Keys are validated only for a selected provider.
/// </summary>
public static class ProviderSetup
{
    public static IServiceCollection AddProviders(this IServiceCollection services)
    {
        services.AddMarketMode();
        services.AddOptions<ApinoktamOptions>()
            .BindConfiguration(ApinoktamOptions.Section)
            .Validate(o => o.PollInterval >= ApinoktamOptions.MinPollInterval, "Apinoktam:PollInterval must be at least 5 minutes.")
            .Validate<IOptions<MarketModeOptions>>(
                (o, m) => !m.Value.Uses(ProviderNames.Apinoktam) || !string.IsNullOrWhiteSpace(o.ApiKey),
                "Apinoktam:ApiKey is required when Market:Bist:Provider=apinoktam.")
            .ValidateOnStart();
        services.AddOptions<AlpacaOptions>()
            .BindConfiguration(AlpacaOptions.Section)
            .ValidateDataAnnotations()
            .Validate<IOptions<MarketModeOptions>>(
                (o, m) => !m.Value.Uses(ProviderNames.Alpaca) || (!string.IsNullOrWhiteSpace(o.KeyId) && !string.IsNullOrWhiteSpace(o.SecretKey)),
                "Alpaca:KeyId and Alpaca:SecretKey are required when Market:Us:Provider=alpaca.")
            .ValidateOnStart();

        services.AddProviderHttp();
        services.AddSingleton<ProviderStateStore>();
        services.AddSingleton<PostgresLocks>();
        services.AddSingleton<SnapshotWriter>();
        services.AddSingleton<ApinoktamRefresher>();
        services.AddSingleton<AlpacaBarsClient>();
        services.AddSingleton<CoverageStore>();
        services.AddSingleton<AlpacaBackfill>();

        services.AddHostedService<OpsCommandService>();
        services.AddHostedService<ApinoktamPolling>();
        services.AddHostedService<ApinoktamStatusService>();
        services.AddHostedService<AlpacaStreamService>();
        services.AddHostedService<ProviderBarApplier>();
        return services;
    }
}
