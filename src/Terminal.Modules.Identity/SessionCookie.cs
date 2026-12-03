using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Terminal.Contracts;

namespace Terminal.Modules.Identity;

internal static class SessionCookie
{
    public const string Name = "terminal.session";
    /// <summary>Sliding: every request in the second half of it issues a fresh cookie.</summary>
    internal static readonly TimeSpan Lifetime = TimeSpan.FromHours(8);

    public static void Configure(CookieAuthenticationOptions options)
    {
        options.Cookie.Name = Name;
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.ExpireTimeSpan = Lifetime;
        options.SlidingExpiration = true;
        options.Events.OnValidatePrincipal = SecurityStampValidator.ValidatePrincipalAsync;
        options.Events.OnRedirectToLogin = context => WriteProblemAsync(
            context.HttpContext, StatusCodes.Status401Unauthorized, ErrorCodes.Unauthorized, "Oturum açman gerekiyor.");
        options.Events.OnRedirectToAccessDenied = context => WriteProblemAsync(
            context.HttpContext, StatusCodes.Status403Forbidden, ErrorCodes.ForbiddenResource, "Bu kaynağa erişim yetkin yok.");
    }

    /// <summary>A scheme that only ever deletes its cookie, kept to the same cookie rules as the session.</summary>
    public static void ConfigureUnused(CookieAuthenticationOptions options)
    {
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Lax;
    }

    private static Task WriteProblemAsync(HttpContext context, int status, string code, string title)
    {
        context.Response.StatusCode = status;
        return context.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = { Status = status, Title = title, Extensions = { ["code"] = code } },
        }).AsTask();
    }
}
