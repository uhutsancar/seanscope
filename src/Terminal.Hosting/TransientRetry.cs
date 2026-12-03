using System.Net.Sockets;
using Confluent.Kafka;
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
        RedisException or RedisTimeoutException or KafkaException or NpgsqlException or SocketException or TimeoutException => true,

        // EF Core's execution strategy reports a database timeout as InvalidOperationException ("likely due to a
        // transient failure") around the NpgsqlException; unrecognised, it stopped the whole API under load.
        InvalidOperationException { InnerException: { } inner } => IsTransient(inner),
        _ => false,
    };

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
