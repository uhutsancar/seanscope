using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Terminal.Contracts;
using Terminal.Modules.Identity;
using Terminal.Modules.MarketRead;
using Terminal.Modules.PaperTrading;

namespace Terminal.Api.Http;

public sealed class AuthRateLimitOptions
{
    public const string Section = "RateLimiting:Auth";

    // plan-00 §13: 10 sign-in/registration attempts per IP per minute. Only the local E2E stack raises it,
    // because every browser test shares 127.0.0.1 behind the Vite proxy.
    [Range(1, 10_000)]
    public int PermitsPerMinute { get; init; } = 10;
}

public sealed class OrderRateLimitOptions
{
    public const string Section = "RateLimiting:Orders";

    // plan-00 §13: 30 order placements per user per minute.
    [Range(1, 10_000)]
    public int PermitsPerMinute { get; init; } = 30;
}

public sealed class ProviderActionRateLimitOptions
{
    public const string Section = "RateLimiting:ProviderActions";

    // plan-05 §4: the chart's "load missing history" button, per user; every accepted request may cost budget.
    [Range(1, 10_000)]
    public int PermitsPerMinute { get; init; } = 3;
}

internal static class RateLimiting
{
    // plan-07 §2: the browser sends one telemetry batch every 30 s; a few spare permits cover page reloads.
    private const int ClientTelemetryPermitsPerMinute = 6;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    public static IServiceCollection AddApiRateLimiting(this IServiceCollection services)
    {
        services.AddOptions<AuthRateLimitOptions>()
            .BindConfiguration(AuthRateLimitOptions.Section)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<OrderRateLimitOptions>()
            .BindConfiguration(OrderRateLimitOptions.Section)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<ProviderActionRateLimitOptions>()
            .BindConfiguration(ProviderActionRateLimitOptions.Section)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        return services.AddRateLimiter(options =>
        {
            options.AddPolicy(IdentityModule.AuthRateLimitPolicy, context => PerMinute(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                context.RequestServices.GetRequiredService<IOptions<AuthRateLimitOptions>>().Value.PermitsPerMinute));
            // Limiting runs before authorization: an anonymous call shares one partition and is then refused with 401.
            options.AddPolicy(PaperTradingModule.OrderRateLimitPolicy, context => PerMinute(
                context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "anonymous",
                context.RequestServices.GetRequiredService<IOptions<OrderRateLimitOptions>>().Value.PermitsPerMinute));
            options.AddPolicy(MarketReadModule.ProviderActionRateLimitPolicy, context => PerMinute(
                context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "anonymous",
                context.RequestServices.GetRequiredService<IOptions<ProviderActionRateLimitOptions>>().Value.PermitsPerMinute));
            options.AddPolicy(ClientTelemetry.RateLimitPolicy, context => PerMinute(
                context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "anonymous",
                ClientTelemetryPermitsPerMinute));
            options.OnRejected = OnRejectedAsync;
        });
    }

    private static RateLimitPartition<string> PerMinute(string key, int permits) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = Window, QueueLimit = 0 });

    private static ValueTask OnRejectedAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            context.HttpContext.Response.Headers.RetryAfter =
                ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        }

        return ProblemResponses.WriteAsync(
            context.HttpContext,
            StatusCodes.Status429TooManyRequests,
            ErrorCodes.RateLimited,
            "Çok fazla deneme yapıldı. Biraz bekleyip tekrar dene.");
    }
}
