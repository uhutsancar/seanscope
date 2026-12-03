using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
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
    public const string DataProtectionApplicationName = "seanscope";
    internal const int MinPasswordLength = 10;
    internal const int MaxFailedSignIns = 5;
    internal static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    public static IServiceCollection AddIdentityModule(this IServiceCollection services)
    {
        services.AddDbContext<IdentityDb>((provider, options) => options
            .UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>(), IdentityDb.ConfigureNpgsql)
            .UseSnakeCaseNamingConvention());

        // One key ring for every API instance and container, so a cookie or CSRF token issued by one is accepted by
        // all and survives a restart. The keys are stored unencrypted, which is acceptable for this local-only project.
        services.AddDataProtection()
            .SetApplicationName(DataProtectionApplicationName)
            .PersistKeysToDbContext<IdentityDb>();

        services
            .AddIdentityCore<TerminalUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = MinPasswordLength;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;

                // Five wrong passwords in a row lock the account for a while, on top of the per-IP auth rate limit
                // (which a guesser spread over many addresses would not hit).
                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = MaxFailedSignIns;
                options.Lockout.DefaultLockoutTimeSpan = LockoutDuration;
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
