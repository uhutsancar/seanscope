using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Terminal.Contracts.Identity;

namespace Terminal.Modules.Identity;

public static class IdentityModule
{
    public const string AuthRateLimitPolicy = "auth";
    internal const int MinPasswordLength = 10;

    public static IServiceCollection AddIdentityModule(this IServiceCollection services)
    {
        services.AddDbContext<IdentityDb>((provider, options) => options
            .UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>(), IdentityDb.ConfigureNpgsql)
            .UseSnakeCaseNamingConvention());

        services
            .AddIdentityCore<TerminalUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = MinPasswordLength;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;
            })
            .AddEntityFrameworkStores<IdentityDb>()
            .AddSignInManager();

        services
            .AddAuthentication(IdentityConstants.ApplicationScheme)
            .AddCookie(IdentityConstants.ApplicationScheme, SessionCookie.Configure);
        services.AddAuthorization();
        services.AddSingleton<DummyPasswordCheck>();
        services.AddScoped<RegistrationEvents>();
        return services;
    }

    /// <summary>Gives an existing user the Admin role claim; it takes effect at their next sign-in. False if not found.</summary>
    public static async Task<bool> GrantAdminAsync(IServiceProvider services, string email, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<TerminalUser>>();
        cancellationToken.ThrowIfCancellationRequested();
        if (await users.FindByEmailAsync(email) is not { } user)
        {
            return false;
        }

        var claims = await users.GetClaimsAsync(user);
        if (!claims.Any(claim => claim.Type == ClaimTypes.Role && claim.Value == Roles.Admin))
        {
            var result = await users.AddClaimAsync(user, new Claim(ClaimTypes.Role, Roles.Admin));
            if (!result.Succeeded)
            {
                throw new InvalidOperationException($"Admin role not granted: {string.Join(", ", result.Errors.Select(e => e.Code))}");
            }
        }

        return true;
    }

    public static IEndpointRouteBuilder MapIdentityEndpoints(this IEndpointRouteBuilder endpoints)
    {
        AuthEndpoints.Map(endpoints);
        return endpoints;
    }
}
