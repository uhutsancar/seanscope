using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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

    /// <summary>
    /// How long a cookie is trusted before its security stamp and session are checked against the database again
    /// (default 30 minutes). This is how long a copied cookie keeps working after its owner signed out, on this
    /// device (the session ends) or everywhere (the stamp is renewed). /api/me checks at once, whatever the age.
    /// </summary>
    internal static readonly TimeSpan StampValidationInterval = TimeSpan.FromMinutes(1);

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
        services.AddOptions<SecurityStampValidatorOptions>().Configure<TimeProvider>((options, time) =>
        {
            options.ValidationInterval = StampValidationInterval;
            // The cookie's issue time comes from the injected clock, so the age it is compared with must too.
            options.TimeProvider = time;
            options.OnRefreshingPrincipal = SessionIds.CarryOver;
        });
        services.AddScoped<SessionStore>();
        // In place of the stock validator AddSignInManager registered: the stamp check also refuses ended sessions.
        services.Replace(ServiceDescriptor.Scoped<ISecurityStampValidator, SessionStampValidator>());

        services
            .AddAuthentication(IdentityConstants.ApplicationScheme)
            .AddCookie(IdentityConstants.ApplicationScheme, SessionCookie.Configure)
            // Never issued, but the security stamp validator signs it out whenever it rejects a session; without the
            // scheme that sign-out threw and a rejected cookie answered 500 instead of 401.
            .AddCookie(IdentityConstants.TwoFactorRememberMeScheme, SessionCookie.ConfigureUnused);
        services.AddAuthorization();
        services.AddSingleton<DummyPasswordCheck>();
        services.AddScoped<RegistrationEvents>();
        return services;
    }

    /// <summary>
    /// Closes hub connections whose session ended after they opened (signed out, signed out everywhere, a deleted
    /// user). Every instance that serves the hubs needs it: the connections it checks are its own.
    /// </summary>
    public static IServiceCollection AddHubSessionChecks(this IServiceCollection services)
    {
        services.AddSingleton<HubSessions>();
        services.AddSingleton<HubSessionFilter>();
        services.AddSingleton<HubSessionValidator>();
        services.AddHostedService(provider => provider.GetRequiredService<HubSessionValidator>());
        services.Configure<HubOptions>(options => options.AddFilter<HubSessionFilter>());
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
