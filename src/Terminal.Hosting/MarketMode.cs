using Microsoft.Extensions.DependencyInjection;
using Terminal.Contracts.Market;

namespace Terminal.Hosting;

public sealed class MarketProviderOptions
{
    public string Provider { get; set; } = ProviderNames.Synthetic;
}

/// <summary>
/// plan-00 §12, read by the API (which feed serves a market) and the worker (which adapters run). It holds no
/// secrets: the provider keys are worker-only settings of their own.
/// </summary>
public sealed class MarketModeOptions
{
    public const string Section = "Market";
    public const string SyntheticMode = "synthetic";
    public const string LiveMode = "live";

    public string Mode { get; set; } = SyntheticMode;
    public MarketProviderOptions Bist { get; set; } = new();
    public MarketProviderOptions Us { get; set; } = new();

    /// <summary>plan-00 §9: every environment with real keys shares the "live" counters; tests use test-* scopes.</summary>
    public string BudgetScope { get; set; } = "live";

    public bool IsLive => Mode == LiveMode;

    public string ProviderFor(string market)
    {
        if (!IsLive)
        {
            return ProviderNames.Synthetic;
        }

        return market switch
        {
            Markets.Bist => Bist.Provider,
            Markets.Us => Us.Provider,
            _ => ProviderNames.Synthetic,
        };
    }

    public string FeedFor(string market) => ProviderFor(market) switch
    {
        ProviderNames.Apinoktam => Feeds.ApinoktamSnapshot,
        ProviderNames.Alpaca => Feeds.AlpacaIex,
        _ => Feeds.Synthetic,
    };

    public bool Uses(string provider) => ProviderFor(Markets.Bist) == provider || ProviderFor(Markets.Us) == provider;

    /// <summary>The feeds in use, each with the markets it serves.</summary>
    public IReadOnlyList<(string Feed, IReadOnlyList<string> Markets)> ActiveFeeds() =>
        new[] { Markets.Bist, Markets.Us }
            .GroupBy(FeedFor)
            .Select(group => (group.Key, (IReadOnlyList<string>)group.ToList()))
            .ToList();
}

public static class MarketModeSetup
{
    public static IServiceCollection AddMarketMode(this IServiceCollection services)
    {
        services.AddOptions<MarketModeOptions>()
            .BindConfiguration(MarketModeOptions.Section)
            .Validate(o => o.Mode is MarketModeOptions.SyntheticMode or MarketModeOptions.LiveMode, "Market:Mode must be synthetic or live.")
            .Validate(o => o.Bist.Provider is ProviderNames.Synthetic or ProviderNames.Apinoktam, "Market:Bist:Provider must be synthetic or apinoktam.")
            .Validate(o => o.Us.Provider is ProviderNames.Synthetic or ProviderNames.Alpaca, "Market:Us:Provider must be synthetic or alpaca.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.BudgetScope), "Market:BudgetScope is required.")
            .ValidateOnStart();
        return services;
    }
}
