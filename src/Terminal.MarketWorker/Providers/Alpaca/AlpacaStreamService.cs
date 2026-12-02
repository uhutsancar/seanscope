using System.Net.WebSockets;
using Microsoft.Extensions.Options;
using Npgsql;
using StackExchange.Redis;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.MarketWorker.Catalog;
using Terminal.MarketWorker.Kafka;

namespace Terminal.MarketWorker.Providers.Alpaca;

public sealed class ConnectionLimitException() : InvalidOperationException("Alpaca refused the connection: connection limit exceeded (406).");

public sealed class LeadershipLostException() : InvalidOperationException("The stream leader lock was lost.");

/// <summary>
/// plan-05 §4 live IEX stream. The free plan allows one connection, so only the worker holding the leader advisory
/// lock connects; when it dies its session ends, the lock goes with it and another worker takes over. Reconnects
/// back off exponentially with jitter (30 s first after 406, at most 5 min) and never fetch missed history.
/// </summary>
internal sealed partial class AlpacaStreamService(
    IHttpMessageHandlerFactory handlers,
    PostgresLocks locks,
    WorkerCatalog catalog,
    IConnectionMultiplexer redis,
    MarketProducer producer,
    ProviderMetrics metrics,
    IOptions<AlpacaOptions> options,
    IOptions<MarketModeOptions> mode,
    TimeProvider time,
    ILogger<AlpacaStreamService> logger) : BackgroundService
{
    private static readonly TimeSpan LeaderRetry = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!mode.Value.Uses(ProviderNames.Alpaca))
        {
            return;
        }

        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            var leader = await TryLeadAsync(stoppingToken);
            if (leader is null)
            {
                await Task.Delay(LeaderRetry, time, stoppingToken);
                continue;
            }

            await using (leader)
            {
                LogLeader(logger);
                await LeadAsync(leader, stoppingToken);
            }
        }
    }

    private async Task<PostgresLock?> TryLeadAsync(CancellationToken stoppingToken)
    {
        try
        {
            return await locks.TryAcquireAsync(LockKind.AlpacaStreamLeader, mode.Value.BudgetScope, stoppingToken);
        }
        catch (NpgsqlException exception)
        {
            LogLockUnavailable(logger, exception.Message);
            return null;
        }
    }

    private async Task LeadAsync(PostgresLock leader, CancellationToken stoppingToken)
    {
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            var start = ReconnectBackoff.Initial;
            try
            {
                await using var session = new AlpacaStreamSession(handlers, catalog, redis, producer, metrics, options.Value, time, logger, leader);
                await session.RunAsync(stoppingToken);
                failures = 1;
            }
            catch (LeadershipLostException)
            {
                await MarkDisconnectedAsync();
                return;
            }
            catch (ConnectionLimitException)
            {
                failures++;
                start = ReconnectBackoff.AfterConnectionLimit;
                metrics.CountStreamConnect(ProviderNames.Alpaca, "connection_limit");
            }
            catch (Exception exception) when (exception is WebSocketException or IOException or HttpRequestException
                or StreamProtocolException or System.Text.Json.JsonException or RedisException)
            {
                failures++;
                metrics.CountStreamConnect(ProviderNames.Alpaca, "failed");
                LogSessionFailed(logger, exception.GetType().Name, exception.Message);
            }

            await MarkDisconnectedAsync();
            await Task.Delay(ReconnectBackoff.Next(failures, start, Random.Shared.NextDouble()), time, stoppingToken);
        }
    }

    private async Task MarkDisconnectedAsync()
    {
        try
        {
            var database = redis.GetDatabase();
            await database.KeyDeleteAsync(RedisKeys.LiveSymbols(Feeds.AlpacaIex));
            await database.HashSetAsync(RedisKeys.FeedStatus(Feeds.AlpacaIex),
            [
                new HashEntry(FeedStatusFields.Status, "disconnected"),
                new HashEntry(FeedStatusFields.HeartbeatAt, time.GetUtcNow().ToUnixTimeMilliseconds()),
                new HashEntry(FeedStatusFields.LiveSymbols, 0),
            ]);
        }
        catch (RedisException exception)
        {
            LogStatusWriteFailed(logger, exception.Message);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "alpaca stream: this worker is the leader")]
    private static partial void LogLeader(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "alpaca stream: leader lock unavailable ({Error})")]
    private static partial void LogLockUnavailable(ILogger logger, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "alpaca stream session ended: {Kind} {Error}")]
    private static partial void LogSessionFailed(ILogger logger, string kind, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "alpaca stream: feed status not written ({Error})")]
    private static partial void LogStatusWriteFailed(ILogger logger, string error);
}
