using System.ComponentModel.DataAnnotations;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Terminal.Contracts.Market;
using Terminal.Hosting.Health;

namespace Terminal.Hosting;

public sealed class KafkaOptions
{
    public const string Section = "Kafka";

    [Required]
    public string BootstrapServers { get; set; } = "";
}

public static partial class KafkaSetup
{
    // The messaging compose advertises the broker on 127.0.0.1:KAFKA_HOST_PORT (repository .env).
    private const string HostPortKey = "KAFKA_HOST_PORT";
    private const string DefaultHostPort = "29092";
    private const int LingerMs = 5;
    private static readonly TimeSpan HealthTimeout = TimeSpan.FromSeconds(3);

    public static IServiceCollection AddKafka(this IServiceCollection services)
    {
        services.AddOptions<KafkaOptions>()
            .BindConfiguration(KafkaOptions.Section)
            .PostConfigure<IConfiguration>((options, configuration) =>
            {
                if (string.IsNullOrWhiteSpace(options.BootstrapServers))
                {
                    options.BootstrapServers = $"127.0.0.1:{configuration[HostPortKey] ?? DefaultHostPort}";
                }
            })
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton(provider => new AdminClientBuilder(new AdminClientConfig
        {
            BootstrapServers = provider.GetRequiredService<IOptions<KafkaOptions>>().Value.BootstrapServers,
        }).Build());
        services.AddHealthChecks().AddCheck<KafkaHealthCheck>("kafka", tags: [HealthEndpoints.ReadyTag], timeout: HealthTimeout);
        return services;
    }

    /// <summary>Producer settings: acks=all, idempotent, linger 5 ms, lz4, 64 KB message ceiling.</summary>
    public static ProducerConfig ProducerConfig(KafkaOptions options) => new()
    {
        BootstrapServers = options.BootstrapServers,
        Acks = Acks.All,
        EnableIdempotence = true,
        LingerMs = LingerMs,
        CompressionType = CompressionType.Lz4,
        MessageMaxBytes = MarketTopics.MaxMessageBytes,
    };

    /// <summary>
    /// A consumer group for one host instance, for broadcast readers that must each see every event. Machine and
    /// process alone are not enough: two hosts in one process (the integration tests start several) would share the
    /// group, split the partitions, and one host would signal events its own clients never receive.
    /// </summary>
    public static string InstanceGroupId(string prefix) =>
        $"{prefix}-{Environment.MachineName}-{Environment.ProcessId}-{Guid.NewGuid():N}";

    public static ConsumerConfig ConsumerConfig(KafkaOptions options, string groupId, AutoOffsetReset offsetReset) => new()
    {
        BootstrapServers = options.BootstrapServers,
        GroupId = groupId,
        EnableAutoCommit = false,
        // Offsets are stored only after a message's effects are durable, then committed explicitly.
        EnableAutoOffsetStore = false,
        AutoOffsetReset = offsetReset,
        PartitionAssignmentStrategy = PartitionAssignmentStrategy.CooperativeSticky,
    };

    /// <summary>
    /// A group rebalance rejects a commit made under the old generation. The stored offsets of partitions this member
    /// keeps go out with its next commit; a moved partition's new owner resumes from the last commit, which inbox-guarded
    /// consumers absorb. Rebuilding the consumer instead makes it leave and rejoin, which rebalances the other members
    /// in turn: two API instances kept each other's alerts engine restarting every 5 s.
    /// </summary>
    public static void CommitThroughRebalance(this IConsumer<string, byte[]> consumer, ILogger logger)
    {
        try
        {
            consumer.Commit();
        }
        catch (KafkaException exception) when (IsRebalance(exception.Error.Code))
        {
            LogCommitDeferred(logger, consumer.MemberId, exception.Error.Code);
        }
    }

    private static bool IsRebalance(ErrorCode code) =>
        code is ErrorCode.IllegalGeneration or ErrorCode.RebalanceInProgress or ErrorCode.UnknownMemberId;

    [LoggerMessage(Level = LogLevel.Information, Message = "kafka commit deferred: group {MemberId} is rebalancing ({Code})")]
    private static partial void LogCommitDeferred(ILogger logger, string memberId, ErrorCode code);
}

internal sealed class KafkaHealthCheck(IAdminClient adminClient) : IHealthCheck
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(2);

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken)
    {
        try
        {
            var cluster = await adminClient.DescribeClusterAsync(new DescribeClusterOptions { RequestTimeout = RequestTimeout });
            return cluster.Nodes.Count > 0 ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("Kafka reported no brokers.");
        }
        catch (KafkaException exception)
        {
            return HealthCheckResult.Unhealthy("Kafka is unreachable.", exception);
        }
    }
}
