using System.Security.Claims;

namespace Terminal.Contracts.Identity;

public static class CurrentUser
{
    // The identity module signs users in with their id in the NameIdentifier claim; other modules read it from here.
    public static Guid GetUserId(this ClaimsPrincipal principal) =>
        Guid.Parse(principal.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? throw new InvalidOperationException("The authenticated principal carries no user id claim."));
}
