using Npgsql;

namespace Terminal.MarketWorker.Providers;

internal enum BudgetOutcome
{
    Acquired,
    Exhausted,
    Unavailable,
}

internal readonly record struct BudgetLease(BudgetOutcome Outcome, int Used, int Limit)
{
    public int Remaining => Limit - Used;

    public static BudgetLease Exhausted { get; } = new(BudgetOutcome.Exhausted, 0, 0);

    public static BudgetLease Unavailable { get; } = new(BudgetOutcome.Unavailable, 0, 0);
}

/// <summary>plan-05 §1: one right to send one request, taken right before the request leaves and never given back.</summary>
internal interface IProviderBudget
{
    Task<BudgetLease> TryAcquireAsync(string provider, string scope, CancellationToken cancellationToken);
}

public sealed class ProviderBudgetExhaustedException(string provider)
    : InvalidOperationException($"The {provider} request budget is used up; no request was sent.");

public sealed class ProviderBudgetUnavailableException(string provider)
    : InvalidOperationException($"The {provider} request budget could not be read; no request was sent.");

/// <summary>
/// The counter lives in market.provider_budgets and moves by one atomic UPDATE, so any number of workers on any
/// number of machines can never send more than request_limit requests in total. A database that does not answer in
/// time means "no right", never "probably fine".
/// </summary>
internal sealed partial class PostgresProviderBudget(NpgsqlDataSource dataSource, TimeProvider time, ILogger<PostgresProviderBudget> logger)
    : IProviderBudget
{
    private static readonly TimeSpan AcquireTimeout = TimeSpan.FromSeconds(3);

    public async Task<BudgetLease> TryAcquireAsync(string provider, string scope, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(AcquireTimeout);
        try
        {
            await using var command = dataSource.CreateCommand("""
                UPDATE market.provider_budgets SET used_requests = used_requests + 1, updated_at = $3
                WHERE provider = $1 AND scope = $2 AND used_requests < request_limit
                RETURNING used_requests, request_limit
                """);
            command.Parameters.Add(new() { Value = provider });
            command.Parameters.Add(new() { Value = scope });
            command.Parameters.Add(new() { Value = time.GetUtcNow() });
            await using var reader = await command.ExecuteReaderAsync(timeout.Token);
            return await reader.ReadAsync(timeout.Token)
                ? new BudgetLease(BudgetOutcome.Acquired, reader.GetInt32(0), reader.GetInt32(1))
                : BudgetLease.Exhausted;
        }
        catch (Exception exception) when (exception is NpgsqlException or TimeoutException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            LogUnavailable(logger, provider, scope, exception.GetType().Name);
            return BudgetLease.Unavailable;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Provider}/{Scope} budget unavailable ({Error}); the request is not sent")]
    private static partial void LogUnavailable(ILogger logger, string provider, string scope, string error);
}
