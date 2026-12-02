using Microsoft.Extensions.Options;
using Npgsql;
using Terminal.Hosting;

namespace Terminal.MarketWorker.Providers;

/// <summary>Lock kinds, the first half of the two-key advisory lock (the second is a hash of the lock's name).</summary>
internal enum LockKind
{
    ApinoktamRefresh = 0x4150_0001,
    AlpacaStreamLeader = 0x4150_0002,
}

/// <summary>
/// Session-level PostgreSQL advisory locks on unpooled connections: disposing closes the session, which releases
/// the lock, and a process that dies loses it the same way. That is what makes the stream leader hand over.
/// </summary>
internal sealed class PostgresLocks(IOptions<DatabaseOptions> options) : IDisposable
{
    private readonly NpgsqlDataSource unpooled = NpgsqlDataSource.Create(
        new NpgsqlConnectionStringBuilder(options.Value.ConnectionString) { Pooling = false }.ConnectionString);

    public async Task<PostgresLock?> TryAcquireAsync(LockKind kind, string name, CancellationToken cancellationToken)
    {
        var connection = await unpooled.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock($1, hashtext($2))", connection);
            command.Parameters.Add(new() { Value = (int)kind });
            command.Parameters.Add(new() { Value = name });
            if (await command.ExecuteScalarAsync(cancellationToken) is true)
            {
                return new PostgresLock(connection);
            }
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }

        await connection.DisposeAsync();
        return null;
    }

    public void Dispose() => unpooled.Dispose();
}

internal sealed class PostgresLock(NpgsqlConnection connection) : IAsyncDisposable
{
    /// <summary>False once the session is gone (the lock went with it).</summary>
    public async Task<bool> IsHeldAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var command = new NpgsqlCommand("SELECT 1", connection);
            await command.ExecuteScalarAsync(cancellationToken);
            return true;
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException)
        {
            return false;
        }
    }

    public ValueTask DisposeAsync() => connection.DisposeAsync();
}
