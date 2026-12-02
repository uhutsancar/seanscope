using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.Modules.PaperTrading.Data;
using Terminal.Modules.PaperTrading.Messaging;

namespace Terminal.Modules.PaperTrading.Fills;

internal sealed record FillCandidate(Guid Id, Guid AccountId, string Currency, string Market, string Side);

/// <summary>
/// plan-04 §5: one quote against the instrument's marketable open orders, best limit first, then oldest. This is a
/// simulation order, not the exchange's. Every fill is its own short transaction guarded by the inbox and the
/// deterministic execution id, so a redelivered quote changes nothing it already changed.
/// </summary>
internal sealed class FillProcessor(IServiceScopeFactory scopes, MarketSessions sessions, TimeProvider time)
{
    public const string Consumer = "paper-fill-engine";
    private const int MaxCandidates = 500;

    public async Task<HashSet<Guid>> InstrumentsWithOpenOrdersAsync(Guid[] instrumentIds, CancellationToken cancellationToken)
    {
        if (instrumentIds.Length == 0)
        {
            return [];
        }

        await using var scope = scopes.CreateAsyncScope();
        var ids = await scope.ServiceProvider.GetRequiredService<PaperDb>().Orders.AsNoTracking()
            .Where(o => (o.Status == OrderStatuses.Open || o.Status == OrderStatuses.PartiallyFilled) && instrumentIds.Contains(o.InstrumentId))
            .Select(o => o.InstrumentId)
            .Distinct()
            .ToListAsync(cancellationToken);
        return [.. ids];
    }

    /// <summary>Returns the number of fills written for this quote.</summary>
    public async Task<int> ProcessAsync(MarketEvent quote, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        if (!FillEligibility.IsUsable(quote, now))
        {
            return 0;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaperDb>();
        var candidates = await CandidatesAsync(db, quote, cancellationToken);
        if (candidates.Count == 0 || !sessions.For(candidates[0].Market).IsOpen(quote.ExchangeTime))
        {
            return 0;
        }

        var liquidity = await QuoteLiquidity.LoadAsync(db, quote, cancellationToken);
        var fills = 0;
        foreach (var candidate in candidates)
        {
            var available = liquidity.For(candidate.Side);
            if (available is null or > 0)
            {
                var filled = await FillAsync(db, candidate, quote, available, now, cancellationToken);
                liquidity.Take(candidate.Side, filled);
                fills += filled > 0 ? 1 : 0;
            }

            db.ChangeTracker.Clear();
        }

        return fills;
    }

    private static Task<List<FillCandidate>> CandidatesAsync(PaperDb db, MarketEvent quote, CancellationToken cancellationToken) =>
        db.Database.SqlQuery<FillCandidate>($"""
            SELECT id, account_id, currency, market, side
            FROM paper.orders
            WHERE instrument_id = {quote.InstrumentId} AND status IN ('open', 'partially_filled')
              AND ((side = 'buy' AND (type = 'market' OR limit_price >= {quote.Ask!.Value}))
                OR (side = 'sell' AND (type = 'market' OR limit_price <= {quote.Bid!.Value})))
            ORDER BY side, type = 'market' DESC,
                     CASE WHEN side = 'buy' THEN -limit_price ELSE limit_price END, created_at, id
            LIMIT {MaxCandidates}
            """).ToListAsync(cancellationToken);

    private static async Task<decimal> FillAsync(
        PaperDb db,
        FillCandidate candidate,
        MarketEvent quote,
        decimal? available,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var executionId = DeterministicId.From(candidate.Id, quote.EventId);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await Inbox.TryRecordAsync(db, Consumer, executionId, now, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            return 0;
        }

        var balance = await Locks.BalanceAsync(db, candidate.AccountId, candidate.Currency, cancellationToken);
        var order = await Locks.OrderAsync(db, candidate.Id, skipLocked: false, cancellationToken);
        var quantity = order is not null && OrderStatuses.IsOpen(order.Status) ? Math.Min(order.Remaining, available ?? order.Remaining) : 0;
        var applied = quantity > 0 && await FillExecution.ApplyAsync(db, order!, balance, quote, quantity, executionId, now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return applied ? quantity : 0;
    }
}
