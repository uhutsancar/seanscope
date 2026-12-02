using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Terminal.Modules.Workspace;

public static class WorkspaceModule
{
    public static IServiceCollection AddWorkspaceModule(this IServiceCollection services) =>
        services.AddDbContext<WorkspaceDb>((provider, options) => options
            .UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>(), WorkspaceDb.ConfigureNpgsql)
            .UseSnakeCaseNamingConvention());

    public static IEndpointRouteBuilder MapWorkspaceEndpoints(this IEndpointRouteBuilder endpoints)
    {
        WorkspaceEndpoints.Map(endpoints);
        WatchlistEndpoints.Map(endpoints);
        return endpoints;
    }
}
