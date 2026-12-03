extern alias worker;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Terminal.Hosting;
using worker::Terminal.MarketWorker.Bars;
using worker::Terminal.MarketWorker.Catalog;
using worker::Terminal.MarketWorker.Kafka;
using worker::Terminal.MarketWorker.Providers;
using worker::Terminal.MarketWorker.Quotes;

namespace Terminal.IntegrationTests.Infrastructure;

/// <summary>Made-up key values: tests look for them in logs and must never find them.</summary>
public static class FakeKeys
{
    public const string Apinoktam = "apinoktam-fake-key-3f9a1c";
    public const string AlpacaKeyId = "PKFAKE7Q2W9E4R";
    public const string AlpacaSecret = "fake-secret-8b7d6c5e4f3a";
}

/// <summary>
/// The worker's provider services in a plain host, in live mode with fake keys, every provider transport pointed at
/// the fake server. Each test passes its own budget scope, so counters, provider state, locks and command consumer
/// groups never mix between tests.
/// </summary>
internal static class ProviderHost
{
    private static readonly string[] Clients = [ProviderClients.Apinoktam, ProviderClients.Alpaca, ProviderClients.AlpacaStream];

    public static IHost Build(
        ApiFixture api,
        FakeProviderServer server,
        string scope,
        CapturedLogs? logs = null,
        TimeProvider? time = null,
        IReadOnlyDictionary<string, string?>? settings = null,
        string? connectionString = null)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders().SetMinimumLevel(LogLevel.Trace).AddFilter("System.Net.Http.HttpClient", LogLevel.Trace);
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }

        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Database:ConnectionString"] = connectionString ?? api.ConnectionString,
            ["Kafka:BootstrapServers"] = api.Messaging.KafkaBootstrapServers,
            ["Redis:Configuration"] = api.Messaging.RedisConfiguration,
            ["Market:Mode"] = "live",
            ["Market:Bist:Provider"] = "apinoktam",
            ["Market:Us:Provider"] = "alpaca",
            ["Market:BudgetScope"] = scope,
            ["Apinoktam:ApiKey"] = FakeKeys.Apinoktam,
            ["Alpaca:KeyId"] = FakeKeys.AlpacaKeyId,
            ["Alpaca:SecretKey"] = FakeKeys.AlpacaSecret,
        };
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            values[key] = value;
        }

        builder.Configuration.AddInMemoryCollection(values);
        builder.Services.AddSingleton(time ?? TimeProvider.System);
        builder.Services.AddTerminalDatabase();
        builder.Services.AddKafka();
        builder.Services.AddRedis();
        builder.Services.AddSingleton<WorkerCatalog>();
        builder.Services.AddSingleton<QuoteConflator>();
        builder.Services.AddSingleton<MarketProducer>();
        builder.Services.AddSingleton<BarRepository>();
        builder.Services.AddProviders();
        builder.Services.AddOutboundAllowlist();
        foreach (var client in Clients)
        {
            builder.Services.AddHttpClient(client).ConfigurePrimaryHttpMessageHandler((handler, _) => server.Attach((SocketsHttpHandler)handler));
        }

        return builder.Build();
    }

    public static string NewScope() => $"test-{Guid.NewGuid():N}"[..30];

    public static async Task SetBudgetAsync(string connectionString, string provider, string scope, int limit, int used)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            INSERT INTO market.provider_budgets (provider, scope, request_limit, used_requests, updated_at)
            VALUES ($1, $2, $3, $4, now())
            ON CONFLICT (provider, scope) DO UPDATE SET request_limit = excluded.request_limit, used_requests = excluded.used_requests
            """, connection);
        command.Parameters.Add(new() { Value = provider });
        command.Parameters.Add(new() { Value = scope });
        command.Parameters.Add(new() { Value = limit });
        command.Parameters.Add(new() { Value = used });
        await command.ExecuteNonQueryAsync();
    }

    public static async Task<int> UsedAsync(string connectionString, string provider, string scope) =>
        (int)(await ScalarAsync(connectionString, "SELECT used_requests FROM market.provider_budgets WHERE provider = $1 AND scope = $2", provider, scope))!;

    public static async Task<object?> ScalarAsync(string connectionString, string sql, params object[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var parameter in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = parameter });
        }

        return await command.ExecuteScalarAsync();
    }
}
