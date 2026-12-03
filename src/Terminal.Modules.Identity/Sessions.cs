using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Terminal.Modules.Identity;

/// <summary>A signed-out session. Its cookie, and every copy of it, is refused from the next check on.</summary>
public sealed class EndedSession
{
    public Guid SessionId { get; init; }
    public DateTimeOffset EndedAt { get; init; }
}

/// <summary>
/// Every sign-in starts a session with an id of its own, carried in the cookie. Signing out ends that one session:
/// the account's other sessions (other browsers, other devices) stay. "Sign out everywhere" renews the security
/// stamp instead, which ends every session of the account at once.
/// </summary>
internal static class SessionIds
{
    public const string ClaimType = "sid";

    public static Claim New() => new(ClaimType, Guid.NewGuid().ToString());

    public static Guid? Of(ClaimsPrincipal? principal) =>
        Guid.TryParse(principal?.FindFirstValue(ClaimType), out var id) ? id : null;

    /// <summary>
    /// The stamp check rebuilds the cookie's principal from the database, which knows nothing of sessions; the
    /// session id is carried over to it, or the next check would find a session without one and end it.
    /// </summary>
    public static Task CarryOver(SecurityStampRefreshingPrincipalContext context)
    {
        if (context.CurrentPrincipal?.FindFirst(ClaimType) is { } session && context.NewPrincipal?.Identity is ClaimsIdentity identity)
        {
            identity.AddClaim(new Claim(ClaimType, session.Value));
        }

        return Task.CompletedTask;
    }
}

/// <summary>The ended sessions, in identity.ended_sessions.</summary>
internal sealed class SessionStore(IdentityDb db, TimeProvider time)
{
    /// <summary>
    /// How long an ended session is remembered. Its cookie is never renewed after the end, so once the cookie's own
    /// lifetime has passed it expires by itself and the row is no longer needed.
    /// </summary>
    public static readonly TimeSpan Retention = SessionCookie.Lifetime * 2;

    /// <summary>
    /// True when the principal belongs to a session that has not been ended. A principal without a session id comes
    /// from a cookie issued before sessions had ids; it cannot be ended on its own, so it is not accepted.
    /// </summary>
    public async Task<bool> IsActiveAsync(ClaimsPrincipal principal, CancellationToken cancellationToken) =>
        SessionIds.Of(principal) is { } id
        && !await db.EndedSessions.AsNoTracking().AnyAsync(s => s.SessionId == id, cancellationToken);

    public async Task<HashSet<Guid>> EndedAmongAsync(IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken) =>
        sessionIds.Count == 0
            ? []
            : [.. await db.EndedSessions.AsNoTracking()
                .Where(s => sessionIds.Contains(s.SessionId))
                .Select(s => s.SessionId)
                .ToListAsync(cancellationToken)];

    public async Task EndAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO identity.ended_sessions (session_id, ended_at) VALUES ({sessionId}, {now}) ON CONFLICT DO NOTHING",
            cancellationToken);
        var expired = now - Retention;
        await db.EndedSessions.Where(s => s.EndedAt < expired).ExecuteDeleteAsync(cancellationToken);
    }
}

/// <summary>
/// Identity's stamp check (at most once a minute per cookie, see IdentityModule.StampValidationInterval), extended
/// with the session: a cookie whose session was signed out is refused like one whose stamp is outdated.
/// </summary>
internal sealed class SessionStampValidator(
    IOptions<SecurityStampValidatorOptions> options,
    SignInManager<TerminalUser> signInManager,
    ILoggerFactory logger,
    SessionStore sessions)
    : SecurityStampValidator<TerminalUser>(options, signInManager, logger)
{
    protected override async Task<TerminalUser?> VerifySecurityStamp(ClaimsPrincipal? principal) =>
        await base.VerifySecurityStamp(principal) is { } user
        && await sessions.IsActiveAsync(principal!, SignInManager.Context.RequestAborted)
            ? user
            : null;
}
