using System.Net;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Terminal.Contracts.Market;
using Terminal.Api.Database;
using Terminal.IntegrationTests.Infrastructure;
using Terminal.Modules.Alerts.Messaging;
using Terminal.Modules.MarketRead;
using Terminal.Modules.PaperTrading.Messaging;
using Testcontainers.Kafka;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;
using Xunit;

[assembly: AssemblyFixture(typeof(ApiFixture))]

namespace Terminal.IntegrationTests.Infrastructure;

public sealed class ApiFixture : IAsyncLifetime
{
    private const string PostgresImage = "postgres:18.4-alpine";
    // The same images infra/messaging/compose.yaml runs.
    private const string KafkaImage = "apache/kafka:4.4.0";
    private const string RedisImage = "redis:8.12.0-alpine";
    private const int TopicPartitions = 3;

    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder(PostgresImage).Build();
    private readonly KafkaContainer kafka = new KafkaBuilder(KafkaImage).Build();
    private readonly RedisContainer redis = new RedisBuilder(RedisImage).Build();
    private int nextClientIp;

    public TerminalApiFactory Factory { get; private set; } = null!;

    public MessagingEndpoints Messaging { get; private set; } = null!;

    public string ConnectionString => postgres.GetConnectionString();

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(postgres.StartAsync(), kafka.StartAsync(), redis.StartAsync());
        Messaging = new MessagingEndpoints(
            $"{kafka.Hostname}:{kafka.GetMappedPublicPort(KafkaBuilder.KafkaPort)}",
            redis.GetConnectionString());
        await CreateTopicsAsync(Messaging.KafkaBootstrapServers);
        Factory = new TerminalApiFactory(postgres.GetConnectionString(), Messaging);
        await ModuleMigrator.MigrateAsync(Factory.Services, NullLogger.Instance, CancellationToken.None);
        await MarketReadModule.SeedAsync(Factory.Services, CancellationToken.None);
    }

    public async ValueTask DisposeAsync()
    {
        await Factory.DisposeAsync();
        await Task.WhenAll(postgres.DisposeAsync().AsTask(), kafka.DisposeAsync().AsTask(), redis.DisposeAsync().AsTask());
    }

    // Every session gets its own client IP so per-IP rate limits never leak between tests.
    public ApiSession CreateSession() => Factory.CreateSession(NextClientIp());

    public async Task<ApiSession> CreateSignedInSessionAsync(CancellationToken cancellationToken)
    {
        var session = CreateSession();
        using var response = await session.RegisterAsync(TestUser.CreateUnique(), cancellationToken);
        response.EnsureSuccessStatusCode();
        return session;
    }

    /// <summary>Signs a new user in and returns the session's cookies, for clients that are not an ApiSession.</summary>
    public async Task<CookieContainer> CreateSignedInCookiesAsync(CancellationToken cancellationToken)
    {
        var cookies = new CookieContainer();
        using var session = Factory.CreateSession(NextClientIp(), cookies);
        using var response = await session.RegisterAsync(TestUser.CreateUnique(), cancellationToken);
        response.EnsureSuccessStatusCode();
        return cookies;
    }

    public async Task<string> CreateEmptyDatabaseAsync(CancellationToken cancellationToken)
    {
        var name = $"db_{Guid.NewGuid():N}";
        var result = await postgres.ExecScriptAsync($"CREATE DATABASE {name};", cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"CREATE DATABASE failed: {result.Stderr}");
        }

        return new NpgsqlConnectionStringBuilder(postgres.GetConnectionString()) { Database = name }.ConnectionString;
    }

    // The broker has auto-creation off like the compose one; the topics are made up front, with fewer partitions.
    private static async Task CreateTopicsAsync(string bootstrapServers)
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = bootstrapServers }).Build();
        string[] topics = [MarketTopics.Trades, MarketTopics.Quotes, MarketTopics.Bars, MarketTopics.Snapshots, MarketTopics.DeadLetter, OpsTopics.Commands, PaperTopics.Orders, AlertTopics.Triggered];
        await admin.CreateTopicsAsync(topics.Select(name =>
            new TopicSpecification { Name = name, NumPartitions = TopicPartitions, ReplicationFactor = 1 }));
    }

    private string NextClientIp()
    {
        var n = Interlocked.Increment(ref nextClientIp);
        return $"10.0.{n / 256}.{n % 256}";
    }
}
