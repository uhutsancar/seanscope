using Microsoft.EntityFrameworkCore;

namespace Terminal.Modules.PaperTrading.Data;

/// <summary>
/// plan-00 §8 lock order, the same in every flow: account row, then balance, then order, then position.
/// The SQL is executed as written (not composed), so FOR UPDATE applies to the row itself.
/// </summary>
internal static class Locks
{
    public static Task AccountAsync(PaperDb db, Guid accountId, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlAsync($"SELECT 1 FROM paper.paper_accounts WHERE id = {accountId} FOR UPDATE", cancellationToken);

    public static async Task<CashBalance> BalanceAsync(PaperDb db, Guid accountId, string currency, CancellationToken cancellationToken)
    {
        var rows = await db.CashBalances
            .FromSql($"SELECT * FROM paper.cash_balances WHERE account_id = {accountId} AND currency = {currency} FOR UPDATE")
            .ToListAsync(cancellationToken);
        return rows.Count == 1 ? rows[0] : throw new InvalidOperationException($"Account {accountId} has no {currency} balance.");
    }

    public static async Task<PaperOrder?> OrderAsync(PaperDb db, Guid orderId, bool skipLocked, CancellationToken cancellationToken)
    {
        var query = skipLocked
            ? db.Orders.FromSql($"SELECT * FROM paper.orders WHERE id = {orderId} FOR UPDATE SKIP LOCKED")
            : db.Orders.FromSql($"SELECT * FROM paper.orders WHERE id = {orderId} FOR UPDATE");
        var rows = await query.ToListAsync(cancellationToken);
        return rows.Count == 1 ? rows[0] : null;
    }

    public static async Task<Position?> PositionAsync(PaperDb db, Guid accountId, Guid instrumentId, CancellationToken cancellationToken)
    {
        var rows = await db.Positions
            .FromSql($"SELECT * FROM paper.positions WHERE account_id = {accountId} AND instrument_id = {instrumentId} FOR UPDATE")
            .ToListAsync(cancellationToken);
        return rows.Count == 1 ? rows[0] : null;
    }

    /// <summary>A buy may open a position: the row is created empty if missing, then locked like any other.</summary>
    public static async Task<Position> PositionForBuyAsync(PaperDb db, Guid accountId, Guid instrumentId, string currency, CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO paper.positions (account_id, instrument_id, quantity, reserved_quantity, avg_cost, currency, version)
            VALUES ({accountId}, {instrumentId}, 0, 0, 0, {currency}, 0)
            ON CONFLICT DO NOTHING
            """,
            cancellationToken);
        return await PositionAsync(db, accountId, instrumentId, cancellationToken)
            ?? throw new InvalidOperationException("The position row vanished after it was created.");
    }
}
