using Microsoft.Extensions.Options;
using Npgsql;
using Terminal.Hosting;

namespace Terminal.MarketWorker.Providers;

internal static class ProviderStatuses
{
    public const string Ok = "ok";
    public const string Failed = "failed";
    public const string CircuitOpen = "circuit_open";
    public const string Disabled = "disabled";
    public const string BudgetExhausted = "budget_exhausted";
}

/// <summary>Machine-readable failure reasons; the client turns them into words.</summary>
internal static class ProviderReasons
{
    public const string Timeout = "timeout";
    public const string RateLimited = "rate_limited";
    public const string CreditsExhausted = "credits_exhausted";
    public const string InvalidKey = "invalid_key";
    public const string InvalidPayload = "invalid_payload";
    public const string BudgetExhausted = "budget_exhausted";
    public const string BudgetUnavailable = "budget_unavailable";
    public const string NetworkError = "network_error";
    public const string MissingKey = "missing_key";

    public static string Http(int status) => $"http_{status}";
}

internal sealed record ProviderState(
    string Status,
    string? Reason,
    DateTimeOffset? BlockedUntil,
    DateTimeOffset? LastSuccessAt,
    DateTimeOffset? LastDataAt,
    DateTimeOffset? LastErrorAt)
{
    public static readonly ProviderState Empty = new(ProviderStatuses.Ok, null, null, null, null, null);

    /// <summary>Disabled waits for an operator; a circuit waits for its time to pass.</summary>
    public bool IsBlocked(DateTimeOffset now) => Status == ProviderStatuses.Disabled || BlockedUntil > now;
}

/// <summary>market.provider_states for this worker's budget scope: shared by every worker instance.</summary>
internal sealed class ProviderStateStore(NpgsqlDataSource dataSource, IOptions<MarketModeOptions> mode, TimeProvider time)
{
    public async Task<ProviderState> GetAsync(string provider, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT status, reason, blocked_until, last_success_at, last_data_at, last_error_at
            FROM market.provider_states WHERE provider = $1 AND scope = $2
            """);
        command.Parameters.Add(new() { Value = provider });
        command.Parameters.Add(new() { Value = mode.Value.BudgetScope });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return ProviderState.Empty;
        }

        return new ProviderState(
            reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            Nullable(reader, 2),
            Nullable(reader, 3),
            Nullable(reader, 4),
            Nullable(reader, 5));
    }

    /// <summary>Requests left in this scope; null when the budget row is missing.</summary>
    public async Task<int?> BudgetRemainingAsync(string provider, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "SELECT request_limit - used_requests FROM market.provider_budgets WHERE provider = $1 AND scope = $2");
        command.Parameters.Add(new() { Value = provider });
        command.Parameters.Add(new() { Value = mode.Value.BudgetScope });
        return await command.ExecuteScalarAsync(cancellationToken) as int?;
    }

    public Task RecordSuccessAsync(string provider, DateTimeOffset? lastDataAt, CancellationToken cancellationToken) =>
        UpsertAsync(provider, ProviderStatuses.Ok, null, null, success: true, lastDataAt, cancellationToken);

    public Task RecordFailureAsync(string provider, string status, string reason, DateTimeOffset? blockedUntil, CancellationToken cancellationToken) =>
        UpsertAsync(provider, status, reason, blockedUntil, success: false, null, cancellationToken);

    private async Task UpsertAsync(
        string provider,
        string status,
        string? reason,
        DateTimeOffset? blockedUntil,
        bool success,
        DateTimeOffset? lastDataAt,
        CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        await using var command = dataSource.CreateCommand("""
            INSERT INTO market.provider_states AS s
                (provider, scope, status, reason, blocked_until, last_success_at, last_data_at, last_error_at, updated_at)
            VALUES ($1, $2, $3, $4, $5, CASE WHEN $6 THEN $8 END, $7, CASE WHEN $6 THEN NULL ELSE $8 END, $8)
            ON CONFLICT (provider, scope) DO UPDATE
            SET status = excluded.status, reason = excluded.reason, blocked_until = excluded.blocked_until,
                last_success_at = coalesce(excluded.last_success_at, s.last_success_at),
                last_data_at = greatest(excluded.last_data_at, s.last_data_at),
                last_error_at = coalesce(excluded.last_error_at, s.last_error_at),
                updated_at = excluded.updated_at
            """);
        object?[] values = [provider, mode.Value.BudgetScope, status, reason, blockedUntil, success, lastDataAt, now];
        foreach (var value in values)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value ?? DBNull.Value });
        }

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static DateTimeOffset? Nullable(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<DateTimeOffset>(ordinal);
}
