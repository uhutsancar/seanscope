extern alias worker;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Terminal.Hosting;
using worker::Terminal.MarketWorker;
using worker::Terminal.MarketWorker.Bars;
using worker::Terminal.MarketWorker.Feed;
using worker::Terminal.MarketWorker.Quotes;

namespace Terminal.IntegrationTests.Infrastructure;

/// <summary>Commits normally until held; while held every batch stays uncommitted, as if the process had died.</summary>
internal sealed class HoldableCommitGate : IBarCommitGate
{
    private volatile bool held;

    public void Hold() => held = true;

    public ValueTask<bool> ShouldCommitAsync(CancellationToken cancellationToken) => ValueTask.FromResult(!held);
}

/// <summary>Which hosted services a test worker runs: tests can split the synthetic feed from the bar builders.</summary>
internal enum WorkerRole
{
    All,
    FeedOnly,
    ConsumersOnly,
}

/// <summary>The market worker's services in a plain host, pointed at the test containers.</summary>
internal static class WorkerHost
{
    public static IHost Build(ApiFixture api, TimeProvider time, IBarCommitGate gate, CapturedLogs logs) =>
        Build(api.ConnectionString, api.Messaging, time, gate, logs, WorkerRole.All);

    public static IHost Build(
        string connectionString,
        MessagingEndpoints messaging,
        TimeProvider time,
        IBarCommitGate gate,
        CapturedLogs logs,
        WorkerRole role)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders().AddProvider(logs);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Database:ConnectionString"] = connectionString,
            ["Kafka:BootstrapServers"] = messaging.KafkaBootstrapServers,
            ["Redis:Configuration"] = messaging.RedisConfiguration,
            ["Synthetic:BackfillDays"] = "0",
            ["Synthetic:AlwaysOpen"] = "true",
        });
        builder.Services.AddSingleton(time);
        builder.Services.AddTerminalDatabase();
        builder.Services.AddKafka();
        builder.Services.AddRedis();
        builder.Services.AddMarketWorker();
        builder.Services.AddSingleton(gate);
        Type[] dropped = role switch
        {
            WorkerRole.FeedOnly => [typeof(BarBuilderService), typeof(QuoteCacheService)],
            WorkerRole.ConsumersOnly => [typeof(FeedProducerService)],
            _ => [],
        };
        foreach (var service in builder.Services.Where(s => dropped.Contains(s.ImplementationType)).ToList())
        {
            builder.Services.Remove(service);
        }

        return builder.Build();
    }
}
