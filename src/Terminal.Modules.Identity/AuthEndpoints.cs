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
        auth.MapPost("/logout-everywhere", LogoutEverywhereAsync).RequireAuthorization();
        endpoints.MapGet("/api/me", GetMeAsync).RequireAuthorization();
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
        await signIn.SignInWithClaimsAsync(user, isPersistent: false, [SessionIds.New()]);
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

        await signIn.SignInWithClaimsAsync(user, isPersistent: false, [SessionIds.New()]);
        var isAdmin = (await users.GetClaimsAsync(user)).Any(claim => claim.Type == ClaimTypes.Role && claim.Value == Roles.Admin);
        return TypedResults.Ok(new MeResponse(user.Id, user.Email!, isAdmin));
    }

    /// <summary>
    /// Signing out ends this session, not only this browser's cookie: a copy of the cookie is refused at its next
    /// check (at most a minute, see IdentityModule) and the session's open hub connections are closed by
    /// HubSessionValidator, instead of both staying valid for the cookie's sliding 8 hours. The account's other
    /// sessions, on other devices, stay signed in.
    /// </summary>
    private static async Task<NoContent> LogoutAsync(HttpContext context, SessionStore sessions, CancellationToken cancellationToken)
    {
        if (SessionIds.Of(context.User) is { } sessionId)
        {
            await sessions.EndAsync(sessionId, cancellationToken);
        }

        await context.SignOutAsync(IdentityConstants.ApplicationScheme);
        return TypedResults.NoContent();
    }

    /// <summary>Renewing the security stamp ends every session of the account, on every device, this one included.</summary>
    private static async Task<NoContent> LogoutEverywhereAsync(
        HttpContext context,
        UserManager<TerminalUser> users,
        SessionStore sessions,
        CancellationToken cancellationToken)
    {
        if (await users.GetUserAsync(context.User) is { } user)
        {
            await users.UpdateSecurityStampAsync(user);
        }

        return await LogoutAsync(context, sessions, cancellationToken);
    }

    /// <summary>
    /// The one request that checks the session against the database every time, however recently the cookie was
    /// checked: the web app asks it when a live connection drops, to tell "signed out elsewhere" from a network
    /// failure at once. Other requests rely on the cookie's periodic check.
    /// </summary>
    private static async Task<Results<Ok<MeResponse>, ProblemHttpResult>> GetMeAsync(
        HttpContext context,
        SignInManager<TerminalUser> signIn,
        SessionStore sessions,
        CancellationToken cancellationToken)
    {
        var principal = context.User;
        if (await signIn.ValidateSecurityStampAsync(principal) is not { } user || !await sessions.IsActiveAsync(principal, cancellationToken))
        {
            await context.SignOutAsync(IdentityConstants.ApplicationScheme);
            return TypedResults.Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Oturumun sona erdi; yeniden giriş yap.",
                extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = ErrorCodes.Unauthorized });
        }

        return TypedResults.Ok(new MeResponse(user.Id, user.Email!, principal.IsInRole(Roles.Admin)));
    }

    private static ProblemHttpResult InvalidCredentials() => TypedResults.Problem(
        statusCode: StatusCodes.Status401Unauthorized,
        title: "E-posta veya parola hatalı.",
        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = ErrorCodes.Unauthorized });

    private static ValidationProblem ValidationFailed(Dictionary<string, string[]> errors) => TypedResults.ValidationProblem(
        errors,
        title: "Gönderilen bilgiler geçersiz.",
        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = ErrorCodes.ValidationFailed });
}
