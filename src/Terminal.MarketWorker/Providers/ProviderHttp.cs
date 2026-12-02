using System.Net;
using Polly;
using Microsoft.Extensions.Options;
using Terminal.Hosting;

namespace Terminal.MarketWorker.Providers;

/// <summary>
/// The innermost handler of a provider client, next to the transport: every request that really leaves takes one
/// right first, so a retry added further out could never send uncounted. The right is not returned on failure.
/// </summary>
internal sealed class BudgetHandler(
    string provider,
    IProviderBudget budget,
    ProviderRequestLog log,
    ProviderMetrics metrics,
    IOptions<MarketModeOptions> mode,
    TimeProvider time) : DelegatingHandler
{
    public static readonly HttpRequestOptionsKey<string> Endpoint = new("provider-endpoint");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // The allowlist also runs further out; checked again here so a refused host can never cost a right.
        if (!OutboundAllowlist.IsAllowed(request.RequestUri))
        {
            throw new OutboundHostRefusedException(request.RequestUri);
        }

        var scope = mode.Value.BudgetScope;
        var lease = await budget.TryAcquireAsync(provider, scope, cancellationToken);
        switch (lease.Outcome)
        {
            case BudgetOutcome.Exhausted:
                metrics.CountRequest(provider, "budget_exhausted");
                throw new ProviderBudgetExhaustedException(provider);
            case BudgetOutcome.Unavailable:
                metrics.CountRequest(provider, "budget_unavailable");
                throw new ProviderBudgetUnavailableException(provider);
        }

        metrics.SetRemaining(provider, lease.Remaining);
        var endpoint = request.Options.TryGetValue(Endpoint, out var name) ? name : "unknown";
        var started = time.GetTimestamp();
        int? status = null;
        var outcome = "no_response";
        try
        {
            var response = await base.SendAsync(request, cancellationToken);
            status = (int)response.StatusCode;
            outcome = response.IsSuccessStatusCode ? "ok" : "http_error";
            return response;
        }
        finally
        {
            metrics.CountRequest(provider, status?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? outcome);
            var duration = (int)time.GetElapsedTime(started).TotalMilliseconds;
            await log.WriteAsync(new ProviderRequest(time.GetUtcNow(), provider, scope, endpoint, status, outcome, duration, lease.Remaining));
        }
    }
}

/// <summary>
/// plan-05 §2: one named client per provider. No redirects, no retries (only a timeout), a 5 MB body ceiling,
/// the secret headers redacted from HttpClient logging, and the budget handler innermost.
/// </summary>
internal static class ProviderClients
{
    public const string Apinoktam = "apinoktam";
    public const string Alpaca = "alpaca";
    public const string AlpacaStream = "alpaca-stream";
    public const long MaxResponseBytes = 5 * 1024 * 1024;

    public static readonly Uri ApinoktamBase = new("https://api.apinoktam.erenozdemir.com.tr/");
    public static readonly Uri AlpacaDataBase = new("https://data.alpaca.markets/");
    public static readonly Uri AlpacaStreamUri = new("wss://stream.data.alpaca.markets/v2/iex");

    public static readonly string[] SecretHeaders = ["x-api-key", "APCA-API-KEY-ID", "APCA-API-SECRET-KEY"];

    private static readonly TimeSpan ApinoktamTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AlpacaTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PooledConnectionLifetime = TimeSpan.FromMinutes(5);

    public static IServiceCollection AddProviderHttp(this IServiceCollection services)
    {
        services.AddSingleton<IProviderBudget, PostgresProviderBudget>();
        services.AddSingleton<ProviderRequestLog>();
        services.AddSingleton<ProviderMetrics>();
        AddBudgeted(services, Apinoktam, ApinoktamBase, ApinoktamTimeout);
        AddBudgeted(services, Alpaca, AlpacaDataBase, AlpacaTimeout);

        // The WebSocket handshake goes through the same allowlisted transport but is not an HTTP budget request.
        services.AddHttpClient(AlpacaStream)
            .ConfigurePrimaryHttpMessageHandler(CreateTransport)
            .RedactLoggedHeaders(SecretHeaders);
        return services;
    }

    public static SocketsHttpHandler CreateTransport() => new()
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = ConnectTimeout,
        PooledConnectionLifetime = PooledConnectionLifetime,
    };

    private static void AddBudgeted(IServiceCollection services, string name, Uri baseAddress, TimeSpan timeout)
    {
        var client = services.AddHttpClient(name, http =>
        {
            http.BaseAddress = baseAddress;
            http.MaxResponseContentBufferSize = MaxResponseBytes;
        });
        client.ConfigurePrimaryHttpMessageHandler(CreateTransport).RedactLoggedHeaders(SecretHeaders);

        // Handlers run outermost first: the timeout wraps the budget handler, which sits right on the transport.
        client.AddResilienceHandler($"{name}-timeout", pipeline => pipeline.AddTimeout(timeout));
        client.AddHttpMessageHandler(provider => ActivatorUtilities.CreateInstance<BudgetHandler>(provider, name));
    }
}
