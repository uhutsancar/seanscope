using System.Buffers.Binary;
using Microsoft.EntityFrameworkCore;

namespace Terminal.Modules.Workspace;

// Transaction-scoped PostgreSQL advisory locks serialise "check, then insert" writes (default provisioning,
// per-user limits, watchlist items) without relying on unique-violation exceptions for flow control.
internal static class AdvisoryLock
{
    private const int UserScope = 0x5753_0001;
    private const int WatchlistScope = 0x5753_0002;

    public static Task ForUserAsync(WorkspaceDb db, Guid userId, CancellationToken cancellationToken) =>
        AcquireAsync(db, UserScope, userId, cancellationToken);

    public static Task ForWatchlistAsync(WorkspaceDb db, Guid watchlistId, CancellationToken cancellationToken) =>
        AcquireAsync(db, WatchlistScope, watchlistId, cancellationToken);

    private static Task<int> AcquireAsync(WorkspaceDb db, int scope, Guid id, CancellationToken cancellationToken)
    {
        var key = Fold(id);
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({scope}, {key})", cancellationToken);
    }

    // Stable across processes and instances; a collision only serialises two unrelated writers.
    private static int Fold(Guid id)
    {
        Span<byte> bytes = stackalloc byte[16];
        id.TryWriteBytes(bytes);
        return BinaryPrimitives.ReadInt32LittleEndian(bytes)
            ^ BinaryPrimitives.ReadInt32LittleEndian(bytes[4..])
            ^ BinaryPrimitives.ReadInt32LittleEndian(bytes[8..])
            ^ BinaryPrimitives.ReadInt32LittleEndian(bytes[12..]);
    }
}
