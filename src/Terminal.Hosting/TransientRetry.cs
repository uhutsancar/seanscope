using System.Net.Sockets;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using StackExchange.Redis;

namespace Terminal.Hosting;

/// <summary>
/// Keeps a long-running loop alive through infrastructure outages (Redis, Kafka or PostgreSQL unreachable, or a
/// laptop waking from sleep): the loop is rebuilt from scratch after a pause instead of stopping the whole host.
/// Anything else is a bug and still stops the host.
/// </summary>
public static partial class TransientRetry
{
    public static readonly TimeSpan DefaultPause = TimeSpan.FromSeconds(5);

    public static bool IsTransient(Exception exception) => exception switch
    {
        // RedisServerException is a RedisException: an "OOM command not allowed" refusal (maxmemory with noeviction)
        // counts as transient, so a consumer waits for memory without moving its offsets.
        RedisException or RedisTimeoutException or KafkaException or SocketException or TimeoutException => true,

        // PostgreSQL says by SQLSTATE whether a statement may pass on a retry (a lost connection, a shutdown, a deadlock,
        // a serialization failure). A unique, check or foreign-key violation or a numeric overflow fails the same way
        // every time: retried, it held a consumer's partition forever and answered a request 503 that never succeeds.
        // The driver's own failures (connecting, reading the stream, an exhausted pool) stay transient.
        PostgresException postgres => postgres.IsTransient || IsRetryableState(postgres.SqlState),
        NpgsqlException => true,

        // EF Core wraps the driver: the execution strategy reports a database timeout as InvalidOperationException
        // ("likely due to a transient failure"), SaveChanges reports any failure as DbUpdateException.
        InvalidOperationException { InnerException: { } inner } => IsTransient(inner),
        DbUpdateException { InnerException: { } inner } => IsTransient(inner),
        _ => false,
    };

    // Not transient to Npgsql, but passing in practice. A missing table, schema or column means the migrations have not
    // run yet (a host started before them, a rolling deploy): a consumer must wait for them rather than dead-letter
    // every message meanwhile. A cancelled statement (statement_timeout, pg_cancel_backend) may pass when run again;
    // a cancellation of our own surfaces as OperationCanceledException instead.
    private static bool IsRetryableState(string sqlState) => sqlState
        is PostgresErrorCodes.UndefinedTable
        or PostgresErrorCodes.InvalidSchemaName
        or PostgresErrorCodes.UndefinedColumn
        or PostgresErrorCodes.QueryCanceled;

    /// <summary>
    /// PostgreSQL refused the statement for a reason a retry cannot change (see <see cref="IsTransient"/>), possibly
    /// wrapped by EF Core. A consumer dead-letters such a message instead of retrying it.
    /// </summary>
    public static bool IsPermanentDatabaseError(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is NpgsqlException npgsql)
            {
                return !IsTransient(npgsql);
            }
        }

        return false;
    }

    public static async Task RunAsync(
        string name,
        Func<CancellationToken, Task> loop,
        ILogger logger,
        TimeProvider time,
        CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await loop(stoppingToken);
                return;
            }
            catch (Exception exception) when (IsTransient(exception) && !stoppingToken.IsCancellationRequested)
            {
                LogRestarting(logger, name, DefaultPause.TotalSeconds, exception);
                await Task.Delay(DefaultPause, time, stoppingToken);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Name} hit an infrastructure error; restarting in {Seconds} s")]
    private static partial void LogRestarting(ILogger logger, string name, double seconds, Exception exception);
}
