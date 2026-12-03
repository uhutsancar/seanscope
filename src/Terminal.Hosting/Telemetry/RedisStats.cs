using System.Diagnostics.Metrics;
using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Terminal.Hosting.Telemetry;

public static class RedisStatsSetup
{
    /// <summary>One process is enough, like the PostgreSQL sampler: the API samples, the worker does not.</summary>
    public static IServiceCollection AddRedisStats(this IServiceCollection services, IConfiguration configuration)
    {
        if (Uri.TryCreate(configuration[TelemetrySetup.EndpointKey], UriKind.Absolute, out _))
        {
            services.AddHostedService<RedisStatsSampler>();
        }

        return services;
    }
}

/// <summary>
/// Redis memory from INFO memory every 15 s. With maxmemory-policy noeviction a full Redis refuses writes and the
/// bar builder stops committing, so used memory approaching the limit is worth seeing before it happens.
/// StackExchange.Redis refuses INFO without admin mode, so the sampler opens a connection of its own with it on: the
/// shared connection stays without FLUSHALL, CONFIG and the other admin commands.
/// </summary>
internal sealed partial class RedisStatsSampler : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    private readonly IOptions<RedisOptions> options;
    private readonly TimeProvider time;
    private readonly ILogger<RedisStatsSampler> logger;
    private volatile Sample? latest;

    public RedisStatsSampler(IOptions<RedisOptions> options, IMeterFactory meters, TimeProvider time, ILogger<RedisStatsSampler> logger)
    {
        this.options = options;
        this.time = time;
        this.logger = logger;
        var meter = meters.Create("Terminal.Redis");
        meter.CreateObservableGauge("redis_memory_used_bytes", () => Observe(latest?.UsedBytes), "By", "Redis used_memory.");
        meter.CreateObservableGauge("redis_memory_max_bytes", () => Observe(latest?.MaxBytes), "By", "Redis maxmemory (0: no limit).");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var configuration = ConfigurationOptions.Parse(options.Value.Configuration);
        configuration.AbortOnConnectFail = false;
        configuration.AllowAdmin = true;
        await using var redis = await ConnectionMultiplexer.ConnectAsync(configuration);

        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            try
            {
                latest = await ReadAsync(redis);
            }
            // RedisCommandException (a command the client refuses) is not a RedisException; it must not stop the host.
            catch (Exception exception) when (exception is RedisException or RedisTimeoutException or RedisCommandException)
            {
                latest = null;
                LogSampleFailed(logger, exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private static async Task<Sample?> ReadAsync(ConnectionMultiplexer redis)
    {
        if (redis.GetEndPoints() is not [var endpoint, ..])
        {
            return null;
        }

        var sections = await redis.GetServer(endpoint).InfoAsync("memory");
        var values = sections.SelectMany(section => section).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        return new Sample(Bytes(values, "used_memory"), Bytes(values, "maxmemory"));
    }

    private static IEnumerable<Measurement<long>> Observe(long? value) => value is { } bytes ? [new Measurement<long>(bytes)] : [];

    private static long? Bytes(Dictionary<string, string> values, string key) =>
        long.TryParse(values.GetValueOrDefault(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bytes) ? bytes : null;

    private sealed record Sample(long? UsedBytes, long? MaxBytes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Redis memory sample failed")]
    private static partial void LogSampleFailed(ILogger logger, Exception exception);
}
