using System.Diagnostics.Metrics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Terminal.Hosting.Telemetry;

public static class PostgresStatsSetup
{
    /// <summary>One process per database is enough: the API samples, the worker does not.</summary>
    public static IServiceCollection AddPostgresStats(this IServiceCollection services, IConfiguration configuration)
    {
        if (Uri.TryCreate(configuration[TelemetrySetup.EndpointKey], UriKind.Absolute, out _))
        {
            services.AddHostedService<PostgresStatsSampler>();
        }

        return services;
    }
}

/// <summary>
/// plan-07 §2: lock waits from pg_stat_activity and the slowest statements from pg_stat_statements, sampled every
/// 15 s. Pool usage comes from Npgsql's own meter. pg_stat_statements needs shared_preload_libraries; without it only
/// the lock gauges report.
/// </summary>
internal sealed partial class PostgresStatsSampler : BackgroundService
{
    private const int SlowQueryCount = 5;
    private const int QueryTextLength = 80;
    private const string UndefinedTable = "42P01";
    private const string ObjectNotInPrerequisiteState = "55000";
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    private readonly NpgsqlDataSource dataSource;
    private readonly TimeProvider time;
    private readonly ILogger<PostgresStatsSampler> logger;
    private volatile Sample latest = new(0, 0, []);
    private bool statementsAvailable = true;

    public PostgresStatsSampler(NpgsqlDataSource dataSource, IMeterFactory meters, TimeProvider time, ILogger<PostgresStatsSampler> logger)
    {
        this.dataSource = dataSource;
        this.time = time;
        this.logger = logger;
        var meter = meters.Create("Terminal.Postgres");
        meter.CreateObservableGauge("postgres_lock_waiting_sessions", () => latest.LockWaiting);
        meter.CreateObservableGauge("postgres_lock_wait_max_seconds", () => latest.LockWaitMaxSeconds);
        meter.CreateObservableGauge("postgres_slow_query_mean_ms", () => latest.SlowQueries.Select(query =>
            new Measurement<double>(query.MeanMs, new KeyValuePair<string, object?>("query", query.Text))));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            try
            {
                latest = await ReadAsync(stoppingToken);
            }
            catch (NpgsqlException exception)
            {
                LogSampleFailed(logger, exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task<Sample> ReadAsync(CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var locks = new NpgsqlCommand(
            """
            SELECT count(*)::int, coalesce(extract(epoch FROM max(now() - query_start)), 0)::float8
            FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND datname = current_database()
            """, connection);
        await using var reader = await locks.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        var waiting = reader.GetInt32(0);
        var maxWait = reader.GetDouble(1);
        await reader.CloseAsync();
        return new Sample(waiting, maxWait, statementsAvailable ? await SlowQueriesAsync(connection, cancellationToken) : []);
    }

    private async Task<IReadOnlyList<SlowQuery>> SlowQueriesAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"""
            SELECT left(regexp_replace(query, '\s+', ' ', 'g'), {QueryTextLength}), mean_exec_time
            FROM pg_stat_statements WHERE dbid = (SELECT oid FROM pg_database WHERE datname = current_database())
            ORDER BY mean_exec_time DESC LIMIT {SlowQueryCount}
            """, connection);
        try
        {
            var queries = new List<SlowQuery>(SlowQueryCount);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                queries.Add(new SlowQuery(reader.GetString(0), reader.GetDouble(1)));
            }

            return queries;
        }
        catch (PostgresException exception) when (exception.SqlState is UndefinedTable or ObjectNotInPrerequisiteState)
        {
            statementsAvailable = false;
            LogStatementsUnavailable(logger, exception.SqlState);
            return [];
        }
    }

    private sealed record Sample(int LockWaiting, double LockWaitMaxSeconds, IReadOnlyList<SlowQuery> SlowQueries);

    private sealed record SlowQuery(string Text, double MeanMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "PostgreSQL statistics sample failed")]
    private static partial void LogSampleFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "pg_stat_statements is not available ({SqlState}); slow-query gauges stay empty")]
    private static partial void LogStatementsUnavailable(ILogger logger, string sqlState);
}
