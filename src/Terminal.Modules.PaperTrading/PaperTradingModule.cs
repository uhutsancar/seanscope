using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Terminal.Contracts.Identity;
using Terminal.Hosting;
using Terminal.Modules.PaperTrading.Accounts;
using Terminal.Modules.PaperTrading.Data;
using Terminal.Modules.PaperTrading.Fills;
using Terminal.Modules.PaperTrading.Jobs;
using Terminal.Modules.PaperTrading.Messaging;
using Terminal.Modules.PaperTrading.Orders;

namespace Terminal.Modules.PaperTrading;

public static class PaperTradingModule
{
    public const string OrderRateLimitPolicy = "paper-orders";

    public static IServiceCollection AddPaperTradingModule(this IServiceCollection services, ApiRoles roles)
    {
        services.AddDbContext<PaperDb>((provider, options) => options
            .UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>(), PaperDb.ConfigureNpgsql)
            .UseSnakeCaseNamingConvention());
        services.AddOptions<PaperOptions>().BindConfiguration(PaperOptions.Section).ValidateOnStart();
        services.AddSingleton<IValidateOptions<PaperOptions>, PaperOptionsValidator>();
        services.AddOptions<FillEngineOptions>().BindConfiguration(FillEngineOptions.Section).ValidateOnStart();
        services.AddOptions<SessionOptions>().BindConfiguration(SessionOptions.Section).ValidateOnStart();

        services.AddSingleton<MarketSessions>();
        services.AddSingleton<PaperMetrics>();
        services.AddSingleton<FillProcessor>();
        services.AddScoped<AccountOpener>();
        services.AddScoped<IUserRegisteredHandler>(provider => provider.GetRequiredService<AccountOpener>());
        services.AddScoped<OrderPlacement>();
        services.AddScoped<OrderTermination>();
        services.AddScoped<OrderExpiry>();
        services.AddScoped<Reconciler>();

        if (roles.HasFlag(ApiRoles.Background))
        {
            services.AddHostedService<FillEngine>();
            services.AddHostedService<OutboxRelay>();
            services.AddHostedService<OrderExpiryJob>();
            services.AddHostedService<ReconciliationJob>();
        }

        if (roles.HasFlag(ApiRoles.Live))
        {
            services.AddHostedService<AccountFanout>();
        }

        return services;
    }

    public static IEndpointRouteBuilder MapPaperTradingEndpoints(this IEndpointRouteBuilder endpoints)
    {
        OrderEndpoints.Map(endpoints);
        AccountEndpoints.Map(endpoints);
        return endpoints;
    }

    public static IEndpointRouteBuilder MapPaperTradingHubs(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHub<AccountHub>("/hubs/account").RequireAuthorization();
        return endpoints;
    }

    /// <summary>The `reconcile` admin command: checks every account and returns how many mismatches it logged.</summary>
    public static async Task<int> ReconcileAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var mismatches = await scope.ServiceProvider.GetRequiredService<Reconciler>().RunAsync([], cancellationToken);
        return mismatches.Count;
    }
}
