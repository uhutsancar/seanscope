using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Terminal.Modules.Alerts.Data;
using Terminal.Modules.Alerts.Engine;
using Terminal.Modules.Alerts.Messaging;

namespace Terminal.Modules.Alerts;

public static class AlertsModule
{
    public static IServiceCollection AddAlertsModule(this IServiceCollection services)
    {
        services.AddDbContext<AlertsDb>((provider, options) => options
            .UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>(), AlertsDb.ConfigureNpgsql)
            .UseSnakeCaseNamingConvention());
        services.AddOptions<AlertEngineOptions>().BindConfiguration(AlertEngineOptions.Section).ValidateOnStart();
        services.AddSingleton<AlertStore>();
        services.AddSingleton<AlertTrigger>();
        services.AddHostedService<AlertEngine>();
        services.AddHostedService<AlertOutboxRelay>();
        services.AddHostedService<AlertFanout>();
        return services;
    }

    public static IEndpointRouteBuilder MapAlertsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        AlertEndpoints.Map(endpoints);
        endpoints.MapHub<AlertHub>("/hubs/alerts").RequireAuthorization();
        return endpoints;
    }
}
