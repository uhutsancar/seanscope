using Terminal.Contracts;
using Terminal.Contracts.Market;
using Terminal.Modules.PaperTrading.Data;
using Terminal.Modules.PaperTrading.Messaging;
using Terminal.Modules.PaperTrading.Orders;

namespace Terminal.Modules.PaperTrading.Fills;

/// <summary>
/// The effects of one fill, applied to rows the caller has already locked (balance, order) plus the position this
/// takes last: the fill row, order progress, cash, reserve, position, ledger lines and the outbox event. A buy whose
/// reserve no longer covers the price is canceled instead, and nothing is filled.
/// </summary>
internal static class FillExecution
{
    public static async Task<bool> ApplyAsync(
        PaperDb db,
        PaperOrder order,
        CashBalance balance,
        MarketEvent quote,
        decimal quantity,
        Guid executionId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var price = order.Side == OrderSides.Buy ? quote.Ask!.Value : quote.Bid!.Value;
        var fillId = Guid.CreateVersion7(now);
        var commission = order.Side == OrderSides.Buy
            ? await BuyAsync(db, order, balance, quantity, price, fillId, now, cancellationToken)
            : await SellAsync(db, order, balance, quantity, price, fillId, now, cancellationToken);
        if (commission is not { } paid)
        {
            return false;
        }

        db.Fills.Add(new Fill
        {
            Id = fillId,
            ExecutionId = executionId,
            OrderId = order.Id,
            AccountId = order.AccountId,
            InstrumentId = order.InstrumentId,
            Side = order.Side,
            Quantity = quantity,
            Price = price,
            Commission = paid,
            QuoteEventId = quote.EventId,
            QuoteSeq = quote.ProviderSequence,
            OccurredAt = quote.ExchangeTime,
        });
        order.AvgFillPrice = Settlement.WeightedAverage(order.FilledQuantity, order.AvgFillPrice ?? 0, quantity, price);
        order.FilledQuantity += quantity;
        order.Status = order.Remaining == 0 ? OrderStatuses.Filled : OrderStatuses.PartiallyFilled;
        order.UpdatedAt = now;
        order.Version++;
        balance.Version++;
        Outbox.Add(db, order, order.Remaining == 0 ? OrderEvents.Filled : OrderEvents.PartiallyFilled, now);
        return true;
    }

    private static async Task<decimal?> BuyAsync(
        PaperDb db,
        PaperOrder order,
        CashBalance balance,
        decimal quantity,
        decimal price,
        Guid fillId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (Settlement.Buy(order.ReservedAmount, order.Remaining, quantity, price, order.CommissionRate) is not { } settled)
        {
            // The price ran past what the reserve covers (a market buy beyond its 5 % buffer). Waiting would retry it on
            // every quote until the session ends, so what is left is canceled and its reserve released instead.
            order.RejectCode = ErrorCodes.PriceBeyondBuffer;
            await OrderTermination.TerminateAsync(db, order, balance, OrderStatuses.Canceled, OrderEvents.Canceled, now, cancellationToken);
            return null;
        }

        var position = await Locks.PositionForBuyAsync(db, order.AccountId, order.InstrumentId, order.Currency, cancellationToken);
        position.AvgCost = Settlement.WeightedAverage(position.Quantity, position.AvgCost, quantity, price);
        position.Quantity += quantity;
        position.Version++;
        balance.Balance -= settled.Cost;
        balance.Reserved -= settled.Closed;
        order.ReservedAmount -= settled.Closed;
        AddLedger(db, order, -settled.Trade, -settled.Commission, settled.Released, fillId, now);
        return settled.Commission;
    }

    private static async Task<decimal?> SellAsync(
        PaperDb db,
        PaperOrder order,
        CashBalance balance,
        decimal quantity,
        decimal price,
        Guid fillId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var position = await Locks.PositionAsync(db, order.AccountId, order.InstrumentId, cancellationToken)
            ?? throw new InvalidOperationException($"Open sell order {order.Id} has no position row.");
        var settled = Settlement.Sell(quantity, price, order.CommissionRate);
        position.Quantity -= quantity;
        position.ReservedQuantity -= quantity;
        position.Version++;
        balance.Balance += settled.Proceeds;
        AddLedger(db, order, settled.Trade, -settled.Commission, released: 0, fillId, now);
        return settled.Commission;
    }

    private static void AddLedger(PaperDb db, PaperOrder order, decimal trade, decimal commission, decimal released, Guid fillId, DateTimeOffset now)
    {
        db.Ledger.AddEntry(order, trade, LedgerKinds.Trade, fillId, now);
        if (commission != 0)
        {
            db.Ledger.AddEntry(order, commission, LedgerKinds.Commission, fillId, now);
        }

        if (released != 0)
        {
            db.Ledger.AddEntry(order, released, LedgerKinds.Release, fillId, now);
        }
    }
}
