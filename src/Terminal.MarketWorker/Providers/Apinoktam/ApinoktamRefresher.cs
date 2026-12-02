using System.Net;
using Microsoft.Extensions.Options;
using Polly.Timeout;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.MarketWorker.Kafka;

namespace Terminal.MarketWorker.Providers.Apinoktam;

internal enum RefreshResult
{
    Refreshed,
    Fresh,
    Coalesced,
    Blocked,
    Failed,
    NotConfigured,
}

/// <summary>
/// plan-05 §3: a refresh is one bulk GET /v1/bist. Refreshes are merged across every worker: within 60 s of the last
/// success the stored data stands; a refresh that finds another running (advisory lock) waits for it and never calls
/// the provider itself. 429 and exhausted credits open a 15-minute circuit; 401/403 disable refreshes until an
/// operator resets the state. Nothing is retried automatically.
/// </summary>
internal sealed partial class ApinoktamRefresher(
    IHttpClientFactory http,
    ProviderStateStore states,
    PostgresLocks locks,
    SnapshotWriter writer,
    MarketProducer producer,
    IOptions<ApinoktamOptions> options,
    IOptions<MarketModeOptions> mode,
    TimeProvider time,
    ILogger<ApinoktamRefresher> logger)
{
    private const string Provider = ProviderNames.Apinoktam;
    private static readonly TimeSpan LockPollInterval = TimeSpan.FromMilliseconds(250);

    public async Task<RefreshResult> RefreshAsync(CancellationToken cancellationToken)
    {
        if (!mode.Value.Uses(Provider))
        {
            return RefreshResult.NotConfigured;
        }

        if (await SkipAsync(cancellationToken) is { } early)
        {
            return early;
        }

        await using var held = await locks.TryAcquireAsync(LockKind.ApinoktamRefresh, mode.Value.BudgetScope, cancellationToken);
        if (held is null)
        {
            await WaitForRunningAsync(cancellationToken);
            return RefreshResult.Coalesced;
        }

        return await SkipAsync(cancellationToken) ?? await CallAsync(cancellationToken);
    }

    private async Task<RefreshResult?> SkipAsync(CancellationToken cancellationToken)
    {
        var state = await states.GetAsync(Provider, cancellationToken);
        var now = time.GetUtcNow();
        if (state.IsBlocked(now))
        {
            return RefreshResult.Blocked;
        }

        return state.LastSuccessAt > now - options.Value.MinRefreshSpacing ? RefreshResult.Fresh : null;
    }

    private async Task WaitForRunningAsync(CancellationToken cancellationToken)
    {
        var deadline = time.GetUtcNow() + options.Value.CoalesceWait;
        while (time.GetUtcNow() < deadline)
        {
            await Task.Delay(LockPollInterval, time, cancellationToken);
            await using var free = await locks.TryAcquireAsync(LockKind.ApinoktamRefresh, mode.Value.BudgetScope, cancellationToken);
            if (free is not null)
            {
                return;
            }
        }
    }

    private async Task<RefreshResult> CallAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.Value.ApiKey))
        {
            return await FailAsync(ProviderStatuses.Failed, ProviderReasons.MissingKey, null, cancellationToken);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, "v1/bist");
        request.Headers.Add("x-api-key", options.Value.ApiKey);
        request.Options.Set(BudgetHandler.Endpoint, "bist-bulk");
        try
        {
            using var response = await http.CreateClient(ProviderClients.Apinoktam).SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            return await HandleAsync(response.StatusCode, body, cancellationToken);
        }
        catch (ProviderBudgetExhaustedException)
        {
            return await FailAsync(ProviderStatuses.BudgetExhausted, ProviderReasons.BudgetExhausted, null, cancellationToken);
        }
        catch (ProviderBudgetUnavailableException)
        {
            return await FailAsync(ProviderStatuses.Failed, ProviderReasons.BudgetUnavailable, null, cancellationToken);
        }
        catch (TimeoutRejectedException)
        {
            return await FailAsync(ProviderStatuses.Failed, ProviderReasons.Timeout, null, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            LogNetworkError(logger, exception.HttpRequestError.ToString());
            return await FailAsync(ProviderStatuses.Failed, ProviderReasons.NetworkError, null, cancellationToken);
        }
    }

    private async Task<RefreshResult> HandleAsync(HttpStatusCode status, byte[] body, CancellationToken cancellationToken)
    {
        var circuitUntil = time.GetUtcNow() + options.Value.CircuitOpenFor;
        switch (status)
        {
            case HttpStatusCode.OK:
                return await StoreAsync(body, cancellationToken);
            case HttpStatusCode.TooManyRequests:
                return await FailAsync(ProviderStatuses.CircuitOpen, ProviderReasons.RateLimited, circuitUntil, cancellationToken);
            case HttpStatusCode.PaymentRequired:
                // Assumed to be how the provider reports used-up credits (not documented by the provider).
                return await FailAsync(ProviderStatuses.CircuitOpen, ProviderReasons.CreditsExhausted, circuitUntil, cancellationToken);
            case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                return await FailAsync(ProviderStatuses.Disabled, ProviderReasons.InvalidKey, null, cancellationToken);
            default:
                return await FailAsync(ProviderStatuses.Failed, ProviderReasons.Http((int)status), null, cancellationToken);
        }
    }

    private async Task<RefreshResult> StoreAsync(byte[] body, CancellationToken cancellationToken)
    {
        var receivedAt = time.GetUtcNow();
        var (snapshot, error) = ApinoktamPayload.Parse(body);
        if (snapshot is null)
        {
            LogInvalidPayload(logger, error!, body.Length);
            await producer.DeadLetterPayloadAsync(Provider, body, error!, cancellationToken);
            return await FailAsync(ProviderStatuses.Failed, ProviderReasons.InvalidPayload, null, cancellationToken);
        }

        foreach (var rejected in snapshot.Rejected)
        {
            LogInvalidItem(logger, rejected.Error);
            await producer.DeadLetterPayloadAsync(Provider, System.Text.Encoding.UTF8.GetBytes(rejected.Raw), rejected.Error, cancellationToken);
        }

        if (snapshot.Quotes.Count == 0)
        {
            // Nothing usable arrived: the stored data stays as it was and the refresh counts as failed.
            return await FailAsync(ProviderStatuses.Failed, ProviderReasons.InvalidPayload, null, cancellationToken);
        }

        var lastDataAt = await writer.WriteAsync(snapshot.Quotes, receivedAt, cancellationToken);
        await states.RecordSuccessAsync(Provider, lastDataAt, cancellationToken);
        LogRefreshed(logger, snapshot.Quotes.Count, snapshot.Rejected.Count);
        return RefreshResult.Refreshed;
    }

    private async Task<RefreshResult> FailAsync(string status, string reason, DateTimeOffset? blockedUntil, CancellationToken cancellationToken)
    {
        await states.RecordFailureAsync(Provider, status, reason, blockedUntil, cancellationToken);
        LogFailed(logger, status, reason);
        return RefreshResult.Failed;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "apinoktam refreshed: {Count} snapshot(s), {Rejected} rejected item(s)")]
    private static partial void LogRefreshed(ILogger logger, int count, int rejected);

    [LoggerMessage(Level = LogLevel.Warning, Message = "apinoktam refresh failed: {Status} ({Reason})")]
    private static partial void LogFailed(ILogger logger, string status, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "apinoktam payload rejected: {Error} ({Bytes} bytes, sent to dlq.v1)")]
    private static partial void LogInvalidPayload(ILogger logger, string error, int bytes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "apinoktam item rejected: {Error} (sent to dlq.v1)")]
    private static partial void LogInvalidItem(ILogger logger, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "apinoktam request failed on the network: {Error}")]
    private static partial void LogNetworkError(ILogger logger, string error);
}
