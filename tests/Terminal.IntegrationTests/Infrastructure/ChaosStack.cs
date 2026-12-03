using Confluent.Kafka;
using Confluent.Kafka.Admin;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Terminal.Api.Database;
using Terminal.Contracts.Market;
using Terminal.Modules.MarketRead;
using Terminal.Modules.PaperTrading.Messaging;
using Testcontainers.Kafka;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;

namespace Terminal.IntegrationTests.Infrastructure;

/// <summary>
/// A private PostgreSQL + Kafka + Redis set and API for one outage test, so pausing a container never
/// disturbs other tests. Pause keeps the mapped ports, so clients reconnect to the same address afterwards.
/// </summary>
internal sealed class ChaosStack : IAsyncDisposable
{
    private const int TopicPartitions = 3;
    // Short timeouts make a paused PostgreSQL fail fast instead of holding each request for 30 s.
    private const string FastFailTimeouts = "Timeout=3;Command Timeout=3";

    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:18.4-alpine").Build();
    private readonly KafkaContainer kafka = new KafkaBuilder("apache/kafka:4.4.0").Build();
    private readonly RedisContainer redis;
    private int nextIp;

    private ChaosStack(RedisContainer redis) => this.redis = redis;

    public TerminalApiFactory Factory { get; private set; } = null!;

    public IContainer Postgres => postgres;

    public IContainer Kafka => kafka;

    public IContainer Redis => redis;

    public string KafkaBootstrapServers { get; private set; } = "";

    public string ConnectionString { get; private set; } = "";

    public MessagingEndpoints Messaging { get; private set; } = null!;

    /// <summary><paramref name="redisOnFixedPort"/> keeps the Redis address across a stop and start.</summary>
    public static async Task<ChaosStack> StartAsync(IReadOnlyDictionary<string, string?> settings, bool redisOnFixedPort = false)
    {
        var redisBuilder = TestRedis.Builder();
        if (redisOnFixedPort)
        {
            redisBuilder = redisBuilder.WithPortBinding(TestRedis.FreePort(), RedisBuilder.RedisPort);
        }

        var stack = new ChaosStack(redisBuilder.Build());
        await Task.WhenAll(stack.postgres.StartAsync(), stack.kafka.StartAsync(), stack.redis.StartAsync());
        stack.KafkaBootstrapServers = $"{stack.kafka.Hostname}:{stack.kafka.GetMappedPublicPort(KafkaBuilder.KafkaPort)}";
        using (var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = stack.KafkaBootstrapServers }).Build())
        {
            string[] topics = [MarketTopics.Trades, MarketTopics.Quotes, MarketTopics.QuotesLive, MarketTopics.Bars, MarketTopics.Snapshots, MarketTopics.DeadLetter, OpsTopics.Commands, PaperTopics.Orders, "alerts.triggered.v1"];
            await admin.CreateTopicsAsync(topics.Select(name => new TopicSpecification { Name = name, NumPartitions = TopicPartitions, ReplicationFactor = 1 }));
        }

        stack.ConnectionString = new NpgsqlConnectionStringBuilder($"{stack.postgres.GetConnectionString()};{FastFailTimeouts}").ConnectionString;
        stack.Messaging = new MessagingEndpoints(stack.KafkaBootstrapServers, stack.redis.GetConnectionString());
        stack.Factory = new TerminalApiFactory(stack.ConnectionString, stack.Messaging, settings);
        await ModuleMigrator.MigrateAsync(stack.Factory.Services, NullLogger.Instance, CancellationToken.None);
        await MarketReadModule.SeedAsync(stack.Factory.Services, CancellationToken.None);
        return stack;
    }

    public async Task<PaperUser> CreateUserAsync(CancellationToken cancellationToken)
    {
        var session = Factory.CreateSession($"10.250.0.{Interlocked.Increment(ref nextIp)}");
        using var response = await session.RegisterAsync(TestUser.CreateUnique(), cancellationToken);
        response.EnsureSuccessStatusCode();
        var account = await session.GetJsonAsync<Terminal.Modules.PaperTrading.AccountResponse>("/api/paper/account", cancellationToken);
        return new PaperUser(session, account.Id);
    }

    public async ValueTask DisposeAsync()
    {
        await Factory.DisposeAsync();
        await Task.WhenAll(postgres.DisposeAsync().AsTask(), kafka.DisposeAsync().AsTask(), redis.DisposeAsync().AsTask());
    }
}
