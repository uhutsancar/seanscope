using Microsoft.AspNetCore.Antiforgery;
using Terminal.Contracts;

namespace Terminal.Api.Http;

public sealed record CsrfTokenResponse(string Token);

internal static class Csrf
{
    public const string HeaderName = "X-CSRF-TOKEN";
    private const string CookieName = "terminal.csrf";

    public static IServiceCollection AddCsrfProtection(this IServiceCollection services) =>
        services.AddAntiforgery(options =>
        {
            options.HeaderName = HeaderName;
            options.Cookie.Name = CookieName;
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
        });

    public static IEndpointRouteBuilder MapCsrfEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/auth/csrf", (HttpContext context, IAntiforgery antiforgery) =>
            TypedResults.Ok(new CsrfTokenResponse(antiforgery.GetAndStoreTokens(context).RequestToken!)));
        return endpoints;
    }

    public static IApplicationBuilder UseCsrfValidation(this IApplicationBuilder app) => app.Use(ValidateAsync);

    private static async Task ValidateAsync(HttpContext context, RequestDelegate next)
    {
        var request = context.Request;
        if (IsStateChanging(request.Method)
            && request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
            && !await context.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(context))
        {
            await ProblemResponses.WriteAsync(
                context,
                StatusCodes.Status403Forbidden,
                ErrorCodes.CsrfTokenInvalid,
                "İstek doğrulanamadı. Sayfayı yenileyip tekrar dene.");
            return;
        }

        await next(context);
    }

    private static bool IsStateChanging(string method) =>
        !(HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method));
}
