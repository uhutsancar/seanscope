using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Npgsql;

namespace Terminal.MarketWorker.Providers;

internal sealed record ProviderRequest(
    DateTimeOffset At,
    string Provider,
    string Scope,
    string Endpoint,
    int? StatusCode,
    string Outcome,
    int DurationMs,
    int Remaining);

/// <summary>plan-00 §9: every request sent is written to market.provider_request_log. Keys and URLs never are.</summary>
internal sealed partial class ProviderRequestLog(NpgsqlDataSource dataSource, ILogger<ProviderRequestLog> logger)
{
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(3);

    /// <summary>The request has already gone out; a failed write is logged, it does not fail the request.</summary>
    public async Task WriteAsync(ProviderRequest request)
    {
        using var timeout = new CancellationTokenSource(WriteTimeout);
        try
        {
            await using var command = dataSource.CreateCommand("""
                INSERT INTO market.provider_request_log (at, provider, scope, endpoint, status_code, outcome, duration_ms, remaining)
                VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
                """);
            object?[] values =
            [
                request.At, request.Provider, request.Scope, request.Endpoint, request.StatusCode, request.Outcome,
                request.DurationMs, request.Remaining,
            ];
            foreach (var value in values)
            {
                command.Parameters.Add(new NpgsqlParameter { Value = value ?? DBNull.Value });
            }

            await command.ExecuteNonQueryAsync(timeout.Token);
        }
        catch (Exception exception) when (exception is NpgsqlException or OperationCanceledException)
        {
            LogWriteFailed(logger, request.Provider, request.Endpoint, request.Outcome, exception.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Provider} {Endpoint} request ({Outcome}) was sent but not logged: {Error}")]
    private static partial void LogWriteFailed(ILogger logger, string provider, string endpoint, string outcome, string error);
}

/// <summary>plan-05 §1 metrics, on the Terminal.MarketWorker.Providers meter.</summary>
internal sealed class ProviderMetrics
{
    public const string MeterName = "Terminal.MarketWorker.Providers";

    private readonly Counter<long> requests;
    private readonly Counter<long> unknownSymbols;
    private readonly Counter<long> streamConnects;
    private readonly ConcurrentDictionary<string, int> remaining = new();
    private readonly ConcurrentDictionary<string, long> lastSuccess = new();

    public ProviderMetrics(IMeterFactory meters)
    {
        var meter = meters.Create(MeterName);
        requests = meter.CreateCounter<long>("provider_requests_total");
        unknownSymbols = meter.CreateCounter<long>("provider_unknown_symbols_total");
        streamConnects = meter.CreateCounter<long>("provider_stream_connect_attempts_total");
        meter.CreateObservableGauge("provider_budget_remaining", () => remaining.Select(pair => Measurement(pair.Value, pair.Key)));
        meter.CreateObservableGauge("provider_last_success_timestamp", () => lastSuccess.Select(pair => Measurement(pair.Value, pair.Key)));
    }

    public void CountRequest(string provider, string status) =>
        requests.Add(1, new KeyValuePair<string, object?>("provider", provider), new KeyValuePair<string, object?>("status", status));

    public void CountUnknownSymbol(string provider) => unknownSymbols.Add(1, new KeyValuePair<string, object?>("provider", provider));

    public void CountStreamConnect(string provider, string outcome) =>
        streamConnects.Add(1, new KeyValuePair<string, object?>("provider", provider), new KeyValuePair<string, object?>("outcome", outcome));

    public void SetRemaining(string provider, int value) => remaining[provider] = value;

    public void MarkSuccess(string provider, DateTimeOffset at) => lastSuccess[provider] = at.ToUnixTimeSeconds();

    private static Measurement<T> Measurement<T>(T value, string provider)
        where T : struct => new(value, new KeyValuePair<string, object?>("provider", provider));
}
