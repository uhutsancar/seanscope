using Npgsql;
using Terminal.Contracts.Market;

namespace Terminal.MarketWorker.Providers.Alpaca;

/// <summary>market.bar_coverage and market.backfill_runs for the alpaca-iex feed, and what users' runs spent.</summary>
internal sealed class CoverageStore(NpgsqlDataSource dataSource, TimeProvider time)
{
    private const int MaxDetailLength = 512;
    private const int MaxSymbolsLength = 1024;

    public async Task<IReadOnlyList<(DateTimeOffset From, DateTimeOffset To)>> RangesAsync(
        Guid instrumentId,
        string interval,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT covered_from, covered_to FROM market.bar_coverage
            WHERE instrument_id = $1 AND feed = $2 AND interval = $3 AND covered_to > $4 AND covered_from < $5
            """);
        object[] values = [instrumentId, Feeds.AlpacaIex, interval, from, to];
        foreach (var value in values)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        }

        var ranges = new List<(DateTimeOffset, DateTimeOffset)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            ranges.Add((reader.GetFieldValue<DateTimeOffset>(0), reader.GetFieldValue<DateTimeOffset>(1)));
        }

        return ranges;
    }

    public async Task AddAsync(Guid instrumentId, string interval, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            INSERT INTO market.bar_coverage AS c (instrument_id, feed, interval, covered_from, covered_to)
            VALUES ($1, $2, $3, $4, $5)
            ON CONFLICT (instrument_id, feed, interval, covered_from) DO UPDATE SET covered_to = greatest(c.covered_to, excluded.covered_to)
            """);
        object[] values = [instrumentId, Feeds.AlpacaIex, interval, from, to];
        foreach (var value in values)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        }

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// Counts a user's run at the pages it really spent instead of the estimate the API reserved. Added rather than
    /// set: a command delivered twice (after a rebalance) runs twice, and the second run's pages are spent too.
    /// An admin's command has no reservation, and nothing is written for it.
    /// </summary>
    public async Task SettleUserRequestAsync(Guid commandId, int pages, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE market.user_backfill_requests SET used_requests = coalesce(used_requests, 0) + $2 WHERE command_id = $1
            """);
        command.Parameters.Add(new NpgsqlParameter { Value = commandId });
        command.Parameters.Add(new NpgsqlParameter { Value = pages });
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task RecordRunAsync(BackfillRequest request, BackfillOutcome outcome, Guid? requestedBy, DateTimeOffset startedAt, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            INSERT INTO market.backfill_runs (id, provider, symbols, interval, range_from, range_to, status, pages, requested_by, started_at, finished_at, detail)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12)
            """);
        var symbols = string.Join(',', request.Symbols);
        var detail = outcome.Detail is { Length: > MaxDetailLength } text ? text[..MaxDetailLength] : outcome.Detail;
        object?[] values =
        [
            Guid.CreateVersion7(startedAt), ProviderNames.Alpaca, symbols.Length > MaxSymbolsLength ? symbols[..MaxSymbolsLength] : symbols, request.Interval,
            request.From, request.To, outcome.Status, outcome.Pages, requestedBy, startedAt, time.GetUtcNow(), detail,
        ];
        foreach (var value in values)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value ?? DBNull.Value });
        }

        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
