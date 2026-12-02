using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using Terminal.Hosting.Health;

namespace Terminal.Hosting;

public sealed class RedisOptions
{
    public const string Section = "Redis";

    [Required]
    public string Configuration { get; set; } = "";
}

public static class RedisSetup
{
    private const string HostPortKey = "REDIS_HOST_PORT";
    private const string DefaultHostPort = "16379";
    private static readonly TimeSpan HealthTimeout = TimeSpan.FromSeconds(3);

    public static IServiceCollection AddRedis(this IServiceCollection services)
    {
        services.AddOptions<RedisOptions>()
            .BindConfiguration(RedisOptions.Section)
            .PostConfigure<IConfiguration>((options, configuration) =>
            {
                if (string.IsNullOrWhiteSpace(options.Configuration))
                {
                    options.Configuration = $"127.0.0.1:{configuration[HostPortKey] ?? DefaultHostPort}";
                }
            })
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // AbortOnConnectFail=false: Redis is a rebuildable cache, the process starts (and reconnects) without it.
        services.AddSingleton<IConnectionMultiplexer>(provider =>
        {
            var configuration = ConfigurationOptions.Parse(provider.GetRequiredService<IOptions<RedisOptions>>().Value.Configuration);
            configuration.AbortOnConnectFail = false;
            return ConnectionMultiplexer.Connect(configuration);
        });
        services.AddHealthChecks().AddCheck<RedisHealthCheck>("redis", tags: [HealthEndpoints.ReadyTag], timeout: HealthTimeout);
        return services;
    }
}

internal sealed class RedisHealthCheck(IConnectionMultiplexer redis) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken)
    {
        try
        {
            await redis.GetDatabase().PingAsync();
            return HealthCheckResult.Healthy();
        }
        catch (Exception exception) when (exception is RedisException or RedisTimeoutException)
        {
            return HealthCheckResult.Unhealthy("Redis is unreachable.", exception);
        }
    }
}
