using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Terminal.Contracts;
using Terminal.Modules.PaperTrading.Data;
using Terminal.Modules.PaperTrading.Messaging;

namespace Terminal.Modules.PaperTrading.Orders;

/// <summary>The fields an order never changes after acceptance: enough to take the balance lock before the order lock.</summary>
internal sealed record OrderKey(Guid Id, Guid AccountId, string Currency);

/// <summary>
/// Cancel and expiry. Both lock balance → order → position, re-read the order under its lock and act
/// only on what they find, so a fill that committed first simply leaves less to release.
/// </summary>
internal sealed class OrderTermination(PaperDb db, TimeProvider time)
{
    public Task<OrderKey?> FindAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken) =>
        db.Orders.AsNoTracking()
            .Where(o => o.Id == orderId && o.AccountId == accountId)
            .Select(o => new OrderKey(o.Id, o.AccountId, o.Currency))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<IResult> CancelAsync(OrderKey key, Guid? idempotencyKey, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (idempotencyKey is { } requestKey)
        {
            var claim = await Idempotency.ClaimAsync(db, key.AccountId, Idempotency.CancelOrder, requestKey, key.Id.ToString("N"), now, cancellationToken);
            if (claim is not Claim.Owned)
            {
                await transaction.RollbackAsync(cancellationToken);
                return claim is Claim.Replay replay ? Problems.Stored(replay.Response.Status, replay.Response.Body) : Problems.KeyReused();
            }
        }

        var balance = await Locks.BalanceAsync(db, key.AccountId, key.Currency, cancellationToken);
        var order = await Locks.OrderAsync(db, key.Id, skipLocked: false, cancellationToken)
            ?? throw new InvalidOperationException($"Order {key.Id} vanished while it was being canceled.");
        var response = CancelResponse(order);
        if (OrderStatuses.IsOpen(order.Status))
        {
            await TerminateAsync(db, order, balance, OrderStatuses.Canceled, OrderEvents.Canceled, now, cancellationToken);
            response = CancelResponse(order);
        }

        await db.SaveChangesAsync(cancellationToken);
        if (idempotencyKey is { } storedKey)
        {
            await Idempotency.StoreAsync(db, key.AccountId, Idempotency.CancelOrder, storedKey, response, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return Problems.Stored(response.Status, response.Body);
    }

    /// <summary>Expires one order if it is still open and past its expiry; an order another worker holds is skipped.</summary>
    public async Task<bool> ExpireAsync(OrderKey key, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var balance = await Locks.BalanceAsync(db, key.AccountId, key.Currency, cancellationToken);
        var order = await Locks.OrderAsync(db, key.Id, skipLocked: true, cancellationToken);
        if (order is null || !OrderStatuses.IsOpen(order.Status) || order.ExpiresAt > now)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        await TerminateAsync(db, order, balance, OrderStatuses.Expired, OrderEvents.Expired, now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>Closes an open order and releases what it still holds; the caller has locked the balance and the order.</summary>
    internal static async Task TerminateAsync(
        PaperDb db,
        PaperOrder order,
        CashBalance balance,
        string status,
        string eventType,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (order.Side == OrderSides.Buy)
        {
            balance.Reserved -= order.ReservedAmount;
            balance.Version++;
            if (order.ReservedAmount > 0)
            {
                db.Ledger.AddEntry(order, order.ReservedAmount, LedgerKinds.Release, fillId: null, now);
            }
        }
        else
        {
            var position = await Locks.PositionAsync(db, order.AccountId, order.InstrumentId, cancellationToken)
                ?? throw new InvalidOperationException($"Open sell order {order.Id} has no position row.");
            position.ReservedQuantity -= order.Remaining;
            position.Version++;
        }

        order.ReservedAmount = 0;
        order.Status = status;
        order.UpdatedAt = now;
        order.Version++;
        Outbox.Add(db, order, eventType, now);
    }

    private static StoredResponse CancelResponse(PaperOrder order) => order.Status is OrderStatuses.Canceled or OrderStatuses.Open or OrderStatuses.PartiallyFilled
        ? new StoredResponse(StatusCodes.Status200OK, Responses.Json(order))
        : new StoredResponse(
            StatusCodes.Status409Conflict,
            Responses.Json(new OrderProblem("Emir gerçekleşmiş, reddedilmiş ya da süresi dolmuş; iptal edilemez.", StatusCodes.Status409Conflict, ErrorCodes.OrderNotCancelable, order.Id)));
}
