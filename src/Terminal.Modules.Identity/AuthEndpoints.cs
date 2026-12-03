using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Terminal.Contracts;
using Terminal.Contracts.Identity;

namespace Terminal.Modules.Identity;

internal static class AuthEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var auth = endpoints.MapGroup("/api/auth");
        auth.MapPost("/register", RegisterAsync).RequireRateLimiting(IdentityModule.AuthRateLimitPolicy);
        auth.MapPost("/login", LoginAsync).RequireRateLimiting(IdentityModule.AuthRateLimitPolicy);
        auth.MapPost("/logout", LogoutAsync).RequireAuthorization();
        endpoints.MapGet("/api/me", GetMe).RequireAuthorization();
    }

    private static async Task<IResult> RegisterAsync(
        CredentialsRequest request,
        UserManager<TerminalUser> users,
        SignInManager<TerminalUser> signIn,
        TimeProvider time,
        RegistrationEvents events,
        CancellationToken cancellationToken)
    {
        if (Credentials.TryRead(request, out var errors) is not { } credentials)
        {
            return ValidationFailed(errors);
        }

        var user = new TerminalUser
        {
            Id = Guid.CreateVersion7(time.GetUtcNow()),
            UserName = credentials.Email,
            Email = credentials.Email,
        };
        var result = await users.CreateAsync(user, credentials.Password);
        if (!result.Succeeded)
        {
            return ValidationFailed(Credentials.ToValidationErrors(result.Errors));
        }

        await events.PublishAsync(new UserRegistered(user.Id, time.GetUtcNow()), cancellationToken);
        await signIn.SignInAsync(user, isPersistent: false);
        return TypedResults.Ok(new MeResponse(user.Id, credentials.Email));
    }

    private static async Task<IResult> LoginAsync(
        CredentialsRequest request,
        UserManager<TerminalUser> users,
        SignInManager<TerminalUser> signIn,
        DummyPasswordCheck dummyPasswordCheck)
    {
        if (Credentials.TryRead(request, out var errors) is not { } credentials)
        {
            return ValidationFailed(errors);
        }

        var user = await users.FindByEmailAsync(credentials.Email);
        if (user is null)
        {
            dummyPasswordCheck.Run(credentials.Password);
            return InvalidCredentials();
        }

        if (await users.IsLockedOutAsync(user))
        {
            // A locked account answers exactly like a wrong password, and Identity would skip the hash for it, so hash
            // a dummy to keep the timing the same: neither the response nor its delay tells a guesser about the lock.
            dummyPasswordCheck.Run(credentials.Password);
            return InvalidCredentials();
        }

        var check = await signIn.CheckPasswordSignInAsync(user, credentials.Password, lockoutOnFailure: true);
        if (!check.Succeeded)
        {
            return InvalidCredentials();
        }

        await signIn.SignInAsync(user, isPersistent: false);
        var isAdmin = (await users.GetClaimsAsync(user)).Any(claim => claim.Type == ClaimTypes.Role && claim.Value == Roles.Admin);
        return TypedResults.Ok(new MeResponse(user.Id, user.Email!, isAdmin));
    }

    /// <summary>
    /// Signing out renews the security stamp, which ends every session of the account rather than only this browser's
    /// cookie: a copied cookie is refused at its next stamp check (at most a minute, see IdentityModule) and open hub
    /// connections are closed by HubSessionValidator, instead of both staying valid for the cookie's sliding 8 hours.
    /// </summary>
    private static async Task<NoContent> LogoutAsync(HttpContext context, UserManager<TerminalUser> users)
    {
        if (await users.GetUserAsync(context.User) is { } user)
        {
            await users.UpdateSecurityStampAsync(user);
        }

        await context.SignOutAsync(IdentityConstants.ApplicationScheme);
        return TypedResults.NoContent();
    }

    private static Ok<MeResponse> GetMe(ClaimsPrincipal principal, UserManager<TerminalUser> users) =>
        TypedResults.Ok(new MeResponse(Guid.Parse(users.GetUserId(principal)!), users.GetUserName(principal)!, principal.IsInRole(Roles.Admin)));

    private static ProblemHttpResult InvalidCredentials() => TypedResults.Problem(
        statusCode: StatusCodes.Status401Unauthorized,
        title: "E-posta veya parola hatalı.",
        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = ErrorCodes.Unauthorized });

    private static ValidationProblem ValidationFailed(Dictionary<string, string[]> errors) => TypedResults.ValidationProblem(
        errors,
        title: "Gönderilen bilgiler geçersiz.",
        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = ErrorCodes.ValidationFailed });
}
