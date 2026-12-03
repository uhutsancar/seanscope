using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Terminal.Contracts.Market;
using Terminal.Modules.MarketRead.Live;
using Terminal.Hosting;
using Terminal.Modules.MarketRead.MarketData;
using Terminal.Modules.MarketRead.Providers;

namespace Terminal.Modules.MarketRead;

public static class MarketReadModule
{
    private const long MaxHubMessageBytes = 32 * 1024;

    public static IServiceCollection AddMarketReadModule(this IServiceCollection services, ApiRoles roles)
    {
        services.AddDbContext<MarketReadDb>((provider, options) => options
            .UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>(), MarketReadDb.ConfigureNpgsql)
            .UseSnakeCaseNamingConvention());
        services.AddMarketMode();
        services.AddSingleton<MarketFeeds>();
        services.AddSingleton<OpsCommandPublisher>();
        services.AddOptions<UserBackfillOptions>()
            .BindConfiguration(UserBackfillOptions.Section)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddScoped<IInstrumentCatalog, InstrumentCatalog>();
        services.AddSingleton<InstrumentDirectory>();
        services.AddSingleton<ITickSizeSource, TickSizeSource>();
        services.AddSingleton<ILatestQuoteSource, LatestQuoteSource>();
        services.AddSingleton<BarPageGate>();
        services.AddSingleton<MarketReadMetrics>();
        services.AddSingleton<LiveSubscriptions>();
        services.AddOptions<MarketHubOptions>()
            .BindConfiguration(MarketHubOptions.Section)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<HubConnectionCounter>();
        services.AddOptions<BarRetentionOptions>()
            .BindConfiguration(BarRetentionOptions.Section)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddScoped<MinuteBarRetention>();
        services.AddSingleton<FeedStatusMonitor>();
        // Feed status labels hub messages (live) and REST quotes and provider status (http); it is one Redis read
        // every two seconds, so it runs wherever either is served.
        if ((roles & (ApiRoles.Http | ApiRoles.Live)) != 0)
        {
            services.AddHostedService(provider => provider.GetRequiredService<FeedStatusMonitor>());
        }

        if (roles.HasFlag(ApiRoles.Live))
        {
            services.AddHostedService<MarketFanout>();
            services.AddHostedService<UsDemandPublisher>();
        }

        if (roles.HasFlag(ApiRoles.Background))
        {
            services.AddHostedService<MinuteBarRetentionJob>();
        }

        services.AddSignalR(options => options.MaximumReceiveMessageSize = MaxHubMessageBytes).AddMessagePackProtocol();
        return services;
    }

    public static IEndpointRouteBuilder MapMarketReadEndpoints(this IEndpointRouteBuilder endpoints)
    {
        InstrumentEndpoints.Map(endpoints);
        QuoteEndpoints.Map(endpoints);
        BarEndpoints.Map(endpoints);
        TickSizeEndpoints.Map(endpoints);
        ProviderStatusEndpoints.Map(endpoints);
        ProviderCommandEndpoints.Map(endpoints);
        return endpoints;
    }

    public static IEndpointRouteBuilder MapMarketReadHubs(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHub<MarketHub>("/hubs/market").RequireAuthorization();
        return endpoints;
    }

    public const string ProviderActionRateLimitPolicy = ProviderCommandEndpoints.RateLimitPolicy;

    public static Task<BudgetChange?> SetBudgetLimitAsync(IServiceProvider services, string provider, int limit, CancellationToken cancellationToken) =>
        ProviderAdmin.SetBudgetLimitAsync(services, provider, limit, cancellationToken);

    public static Task<bool> ResetProviderStateAsync(IServiceProvider services, string provider, CancellationToken cancellationToken) =>
        ProviderAdmin.ResetStateAsync(services, provider, cancellationToken);

    public static async Task<int> SeedAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        return await CatalogSeed.SeedAsync(
            scope.ServiceProvider.GetRequiredService<MarketReadDb>(),
            scope.ServiceProvider.GetRequiredService<TimeProvider>(),
            cancellationToken);
    }
}
