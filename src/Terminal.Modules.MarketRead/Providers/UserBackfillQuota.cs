using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Terminal.Modules.MarketRead.MarketData;

namespace Terminal.Modules.MarketRead.Providers;

/// <summary>How much of the shared provider budget users' "load missing history" requests may spend.</summary>
public sealed class UserBackfillOptions
{
    public const string Section = "UserBackfill";

    /// <summary>
    /// Provider requests one account's backfills may spend in 24 hours. The budget is shared and never refills, so
    /// without a share of its own one account pressing the button on every chart could spend it for everyone.
    /// </summary>
    [Range(1, 10_000)]
    public int PerUserPerDay { get; init; } = 20;

    /// <summary>
    /// Provider requests all accounts' backfills together may spend in 24 hours. Registration is open, so a share per
    /// account alone would not hold: many accounts, each inside its own share, could still spend the whole budget.
    /// </summary>
    [Range(1, 100_000)]
    public int AllUsersPerDay { get; init; } = 100;
}

/// <summary>Provider requests counted against the user's share and against everyone's in the last 24 hours.</summary>
internal sealed record QuotaUse(int ByUser, int ByAll);

/// <summary>
/// The users' shares of the provider budget. A request is counted from the moment it is accepted, at its estimate
/// (which the worker never exceeds: the command carries it as its page cap), and from the moment it has run, at
/// what it really spent; so neither a burst of requests nor queued or running ones can pass a share unseen.
/// </summary>
internal static class UserBackfillQuota
{
    public static readonly TimeSpan Window = TimeSpan.FromDays(1);

    // Rows past the window no longer count; each reservation deletes the ones older than this.
    private static readonly TimeSpan Retention = Window * 2;
    private const string LockName = "market.user_backfill_quota";

    public static async Task<QuotaUse> UseAsync(MarketReadDb db, Guid userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var since = now - Window;
        var window = db.UserBackfillRequests.AsNoTracking().Where(r => r.RequestedAt >= since);
        var byUser = await window.Where(r => r.UserId == userId).SumAsync(r => r.UsedRequests ?? r.ReservedRequests, cancellationToken);
        var byAll = await window.SumAsync(r => r.UsedRequests ?? r.ReservedRequests, cancellationToken);
        return new QuotaUse(byUser, byAll);
    }

    /// <summary>The reason code of the share <paramref name="requests"/> more would exceed, or null when both hold.</summary>
    public static string? Refusal(UserBackfillOptions limits, QuotaUse use, int requests) =>
        use.ByUser + requests > limits.PerUserPerDay ? ProviderReasonCodes.UserQuota
        : use.ByAll + requests > limits.AllUsersPerDay ? ProviderReasonCodes.SharedQuota
        : null;

    /// <summary>
    /// Counts an accepted request at its estimate, unless that would exceed a share: then nothing is written and the
    /// refusal's reason code is returned. Checking and writing are one step for every API instance at once.
    /// </summary>
    public static async Task<string?> TryReserveAsync(
        MarketReadDb db,
        UserBackfillOptions limits,
        Guid userId,
        Guid commandId,
        int requests,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({LockName}, 0))", cancellationToken);
        var expired = now - Retention;
        await db.UserBackfillRequests.Where(r => r.RequestedAt < expired).ExecuteDeleteAsync(cancellationToken);
        if (Refusal(limits, await UseAsync(db, userId, now, cancellationToken), requests) is { } refusal)
        {
            return refusal;
        }

        db.UserBackfillRequests.Add(new UserBackfillRequest { CommandId = commandId, UserId = userId, RequestedAt = now, ReservedRequests = requests });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    /// <summary>A reserved request that was never sent will never run: its estimate stops counting.</summary>
    public static Task ReleaseAsync(MarketReadDb db, Guid commandId, CancellationToken cancellationToken) =>
        db.UserBackfillRequests.Where(r => r.CommandId == commandId).ExecuteDeleteAsync(cancellationToken);
}
