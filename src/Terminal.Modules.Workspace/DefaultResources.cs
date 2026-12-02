using Microsoft.EntityFrameworkCore;

namespace Terminal.Modules.Workspace;

// A user's first visit gets one workspace and the "Favoriler" list. Concurrent first requests wait on the
// per-user lock, re-check, and find what the winner created, so exactly one of each is ever inserted.
internal static class DefaultResources
{
    public const string WorkspaceName = "Ana çalışma alanı";
    public const string WatchlistName = "Favoriler";
    private const long InitialVersion = 1;

    public static async Task EnsureAsync(WorkspaceDb db, Guid userId, TimeProvider time, CancellationToken cancellationToken)
    {
        if (await HasBothAsync(db, userId, cancellationToken))
        {
            return;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await AdvisoryLock.ForUserAsync(db, userId, cancellationToken);
        var now = time.GetUtcNow();
        if (!await db.Workspaces.AnyAsync(w => w.UserId == userId, cancellationToken))
        {
            db.Workspaces.Add(NewWorkspace(userId, WorkspaceName, position: 0, now));
        }

        if (!await db.Watchlists.AnyAsync(w => w.UserId == userId, cancellationToken))
        {
            db.Watchlists.Add(NewWatchlist(userId, WatchlistName, position: 0, now));
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public static UserWorkspace NewWorkspace(Guid userId, string name, int position, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        UserId = userId,
        Name = name,
        Position = position,
        LayoutSchemaVersion = LayoutValidator.SupportedSchemaVersion,
        Version = InitialVersion,
        UpdatedAt = now,
    };

    public static Watchlist NewWatchlist(Guid userId, string name, int position, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        UserId = userId,
        Name = name,
        Position = position,
        Version = InitialVersion,
    };

    private static async Task<bool> HasBothAsync(WorkspaceDb db, Guid userId, CancellationToken cancellationToken) =>
        await db.Workspaces.AnyAsync(w => w.UserId == userId, cancellationToken)
        && await db.Watchlists.AnyAsync(w => w.UserId == userId, cancellationToken);
}
