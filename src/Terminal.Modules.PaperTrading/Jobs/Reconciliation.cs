using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Terminal.Hosting;
using Terminal.Modules.PaperTrading.Data;

namespace Terminal.Modules.PaperTrading.Jobs;

internal sealed record MismatchRow(Guid AccountId, string Subject, decimal Expected, decimal Actual);

internal sealed record Mismatch(string Check, Guid AccountId, string Subject, decimal Expected, decimal Actual, IReadOnlyList<Guid> RelatedIds);

/// <summary>
/// Paper account reconciliation. Read-only: a mismatch is logged with the ids involved and counted, never repaired or deleted.
/// Balance must equal the cash ledger, reserves the open orders' remaining reserve, positions the net fills.
/// </summary>
internal sealed partial class Reconciler(PaperDb db, PaperMetrics metrics, ILogger<Reconciler> logger)
{
    public const string BalanceCheck = "balance";
    public const string ReservedCheck = "reserved";
    public const string PositionCheck = "position";
    public const string ReservedQuantityCheck = "reserved_quantity";
    private const int RelatedLimit = 20;

    /// <summary>An empty list checks every account.</summary>
    public async Task<IReadOnlyList<Mismatch>> RunAsync(Guid[] accountIds, CancellationToken cancellationToken)
    {
        var found = new List<Mismatch>();
        foreach (var row in await BalancesAsync(accountIds, cancellationToken))
        {
            found.Add(await DescribeAsync(BalanceCheck, row, cancellationToken));
        }

        foreach (var row in await ReservesAsync(accountIds, cancellationToken))
        {
            found.Add(await DescribeAsync(ReservedCheck, row, cancellationToken));
        }

        foreach (var row in await PositionsAsync(accountIds, cancellationToken))
        {
            found.Add(await DescribeAsync(PositionCheck, row, cancellationToken));
        }

        foreach (var row in await ReservedQuantitiesAsync(accountIds, cancellationToken))
        {
            found.Add(await DescribeAsync(ReservedQuantityCheck, row, cancellationToken));
        }

        foreach (var mismatch in found)
        {
            metrics.RecordMismatch(mismatch.Check);
            LogMismatch(logger, mismatch.Check, mismatch.AccountId, mismatch.Subject, mismatch.Expected, mismatch.Actual, string.Join(',', mismatch.RelatedIds));
        }

        return found;
    }

    private Task<List<MismatchRow>> BalancesAsync(Guid[] ids, CancellationToken cancellationToken) => db.Database.SqlQuery<MismatchRow>($"""
        SELECT b.account_id AS account_id, b.currency AS subject, COALESCE(l.total, 0) AS expected, b.balance AS actual
        FROM paper.cash_balances b
        LEFT JOIN (SELECT account_id, currency, SUM(amount) AS total FROM paper.ledger_entries
                   WHERE kind IN ('trade', 'commission', 'initial_deposit') GROUP BY account_id, currency) l
          ON l.account_id = b.account_id AND l.currency = b.currency
        WHERE b.balance <> COALESCE(l.total, 0) AND (cardinality({ids}) = 0 OR b.account_id = ANY({ids}))
        """).ToListAsync(cancellationToken);

    private Task<List<MismatchRow>> ReservesAsync(Guid[] ids, CancellationToken cancellationToken) => db.Database.SqlQuery<MismatchRow>($"""
        SELECT b.account_id AS account_id, b.currency AS subject, COALESCE(o.total, 0) AS expected, b.reserved AS actual
        FROM paper.cash_balances b
        LEFT JOIN (SELECT account_id, currency, SUM(reserved_amount) AS total FROM paper.orders
                   WHERE status IN ('open', 'partially_filled') GROUP BY account_id, currency) o
          ON o.account_id = b.account_id AND o.currency = b.currency
        WHERE b.reserved <> COALESCE(o.total, 0) AND (cardinality({ids}) = 0 OR b.account_id = ANY({ids}))
        """).ToListAsync(cancellationToken);

    private Task<List<MismatchRow>> PositionsAsync(Guid[] ids, CancellationToken cancellationToken) => db.Database.SqlQuery<MismatchRow>($"""
        SELECT p.account_id AS account_id, p.instrument_id::text AS subject, COALESCE(f.net, 0) AS expected, p.quantity AS actual
        FROM paper.positions p
        LEFT JOIN (SELECT account_id, instrument_id, SUM(CASE WHEN side = 'buy' THEN quantity ELSE -quantity END) AS net
                   FROM paper.fills GROUP BY account_id, instrument_id) f
          ON f.account_id = p.account_id AND f.instrument_id = p.instrument_id
        WHERE p.quantity <> COALESCE(f.net, 0) AND (cardinality({ids}) = 0 OR p.account_id = ANY({ids}))
        """).ToListAsync(cancellationToken);

    private Task<List<MismatchRow>> ReservedQuantitiesAsync(Guid[] ids, CancellationToken cancellationToken) => db.Database.SqlQuery<MismatchRow>($"""
        SELECT p.account_id AS account_id, p.instrument_id::text AS subject, COALESCE(o.remaining, 0) AS expected,
               p.reserved_quantity AS actual
        FROM paper.positions p
        LEFT JOIN (SELECT account_id, instrument_id, SUM(quantity - filled_quantity) AS remaining FROM paper.orders
                   WHERE side = 'sell' AND status IN ('open', 'partially_filled') GROUP BY account_id, instrument_id) o
          ON o.account_id = p.account_id AND o.instrument_id = p.instrument_id
        WHERE p.reserved_quantity <> COALESCE(o.remaining, 0) AND (cardinality({ids}) = 0 OR p.account_id = ANY({ids}))
        """).ToListAsync(cancellationToken);

    private async Task<Mismatch> DescribeAsync(string check, MismatchRow row, CancellationToken cancellationToken)
    {
        var instrumentId = check is PositionCheck or ReservedQuantityCheck ? Guid.Parse(row.Subject) : Guid.Empty;
        var related = check switch
        {
            BalanceCheck => await db.Ledger.AsNoTracking()
                .Where(l => l.AccountId == row.AccountId && l.Currency == row.Subject)
                .OrderByDescending(l => l.Id).Take(RelatedLimit).Select(l => l.Id).ToListAsync(cancellationToken),
            ReservedCheck => await OpenOrderIdsAsync(o => o.AccountId == row.AccountId && o.Currency == row.Subject, cancellationToken),
            PositionCheck => await db.Fills.AsNoTracking()
                .Where(f => f.AccountId == row.AccountId && f.InstrumentId == instrumentId)
                .OrderByDescending(f => f.Id).Take(RelatedLimit).Select(f => f.Id).ToListAsync(cancellationToken),
            _ => await OpenOrderIdsAsync(
                o => o.AccountId == row.AccountId && o.InstrumentId == instrumentId && o.Side == OrderSides.Sell,
                cancellationToken),
        };
        return new Mismatch(check, row.AccountId, row.Subject, row.Expected, row.Actual, related);
    }

    private Task<List<Guid>> OpenOrderIdsAsync(System.Linq.Expressions.Expression<Func<PaperOrder, bool>> filter, CancellationToken cancellationToken) =>
        db.Orders.AsNoTracking()
            .Where(o => o.Status == OrderStatuses.Open || o.Status == OrderStatuses.PartiallyFilled)
            .Where(filter)
            .OrderByDescending(o => o.Id).Take(RelatedLimit).Select(o => o.Id)
            .ToListAsync(cancellationToken);

    [LoggerMessage(Level = LogLevel.Error, Message = "reconciliation mismatch ({Check}) account {AccountId} {Subject}: expected {Expected}, actual {Actual}; related ids {RelatedIds}")]
    private static partial void LogMismatch(ILogger logger, string check, Guid accountId, string subject, decimal expected, decimal actual, string relatedIds);
}

internal sealed class ReconciliationJob(IServiceScopeFactory scopes, TimeProvider time, ILogger<ReconciliationJob> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        await TransientRetry.RunAsync(nameof(ReconciliationJob), RunAsync, logger, time, stoppingToken);
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<Reconciler>().RunAsync([], stoppingToken);
        }
    }
}
