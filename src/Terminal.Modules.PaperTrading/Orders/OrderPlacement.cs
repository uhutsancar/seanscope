using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Terminal.Contracts;
using Terminal.Contracts.Market;
using Terminal.Modules.PaperTrading.Data;
using Terminal.Modules.PaperTrading.Fills;
using Terminal.Modules.PaperTrading.Messaging;

namespace Terminal.Modules.PaperTrading.Orders;

internal sealed record Rejection(string Code, string Title);

/// <summary>What the market says before any lock: a refusal, or the price the reserve is computed from.</summary>
internal sealed record MarketCheck(Rejection? Rejection, decimal ReferencePrice);

/// <summary>
/// POST /api/paper/orders (plan-04 §3) in one short transaction: idempotency claim, account lock, reserve, order,
/// ledger, outbox and the stored response commit together. Business refusals are kept as Rejected orders and
/// stored under the key like any other answer.
/// </summary>
internal sealed class OrderPlacement(
    PaperDb db,
    ITickSizeSource ticks,
    ILatestQuoteSource quotes,
    MarketSessions sessions,
    IOptions<PaperOptions> options,
    TimeProvider time)
{
    public const int MaxOpenOrders = 200;
    private static readonly TimeSpan GtcLifetime = TimeSpan.FromDays(30);

    public async Task<IResult> PlaceAsync(Guid accountId, Guid key, NormalizedOrder request, InstrumentRef instrument, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var market = await CheckMarketAsync(request, instrument, now, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var claim = await Idempotency.ClaimAsync(db, accountId, Idempotency.PlaceOrder, key, request.Hash(), now, cancellationToken);
        if (claim is not Claim.Owned)
        {
            await transaction.RollbackAsync(cancellationToken);
            return claim is Claim.Replay replay ? Problems.Stored(replay.Response.Status, replay.Response.Body) : Problems.KeyReused();
        }

        await Locks.AccountAsync(db, accountId, cancellationToken);
        var order = NewOrder(accountId, request, instrument, now);
        db.Orders.Add(order);
        var rejection = market.Rejection
            ?? await CheckOpenOrderLimitAsync(accountId, cancellationToken)
            ?? await ReserveAsync(order, market.ReferencePrice, now, cancellationToken);
        var response = rejection is null ? Accept(order, now) : Reject(order, rejection, now);
        await db.SaveChangesAsync(cancellationToken);
        await Idempotency.StoreAsync(db, accountId, Idempotency.PlaceOrder, key, response, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Problems.Stored(response.Status, response.Body);
    }

    private async Task<MarketCheck> CheckMarketAsync(NormalizedOrder request, InstrumentRef instrument, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!sessions.For(instrument.Market).IsOpen(now))
        {
            return Refuse(ErrorCodes.MarketClosed, "Piyasa şu an kapalı; emir seans içinde verilebilir.");
        }

        if (request.LimitPrice is { } limit)
        {
            var table = await ticks.GetAsync(cancellationToken);
            return table.IsOnTick(instrument.Market, limit)
                ? new MarketCheck(null, limit)
                : Refuse(ErrorCodes.InvalidTickSize, $"Limit fiyat {Amount.Text(table.TickFor(instrument.Market, limit))} adımının katı olmalı.");
        }

        var quote = await quotes.GetAsync(instrument.Id, cancellationToken);
        return quote is not null && FillEligibility.IsLiveFeed(quote.Feed) && FillEligibility.IsFresh(quote.AsOf, now)
            ? new MarketCheck(null, request.Side == OrderSides.Buy ? quote.Ask : quote.Bid)
            : Refuse(ErrorCodes.NoFreshQuote, "Güncel fiyat verisi yok; piyasa emri verilemez.");
    }

    private async Task<Rejection?> CheckOpenOrderLimitAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var open = await db.Orders.CountAsync(
            o => o.AccountId == accountId && (o.Status == OrderStatuses.Open || o.Status == OrderStatuses.PartiallyFilled),
            cancellationToken);
        return open >= MaxOpenOrders ? new Rejection(ErrorCodes.ValidationFailed, $"En fazla {MaxOpenOrders} açık emir olabilir.") : null;
    }

    private async Task<Rejection?> ReserveAsync(PaperOrder order, decimal referencePrice, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (order.Side == OrderSides.Sell)
        {
            var position = await Locks.PositionAsync(db, order.AccountId, order.InstrumentId, cancellationToken);
            if (position is null || position.Quantity - position.ReservedQuantity < order.Quantity)
            {
                return new Rejection(ErrorCodes.InsufficientPosition, "Satılabilir adet yetersiz.");
            }

            position.ReservedQuantity += order.Quantity;
            position.Version++;
            return null;
        }

        var balance = await Locks.BalanceAsync(db, order.AccountId, order.Currency, cancellationToken);
        var reserve = order.Type == OrderTypes.Limit
            ? Settlement.LimitBuyReserve(order.Quantity, referencePrice, order.CommissionRate)
            : Settlement.MarketBuyReserve(order.Quantity, referencePrice, order.CommissionRate);
        if (balance.Balance - balance.Reserved < reserve)
        {
            return new Rejection(ErrorCodes.InsufficientBuyingPower, "Kullanılabilir bakiye yetersiz.");
        }

        balance.Reserved += reserve;
        balance.Version++;
        order.ReservedAmount = reserve;
        db.Ledger.AddEntry(order, reserve, LedgerKinds.Reserve, fillId: null, now);
        return null;
    }

    private PaperOrder NewOrder(Guid accountId, NormalizedOrder request, InstrumentRef instrument, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        AccountId = accountId,
        InstrumentId = instrument.Id,
        Market = instrument.Market,
        Currency = instrument.Currency,
        Side = request.Side,
        Type = request.Type,
        Tif = request.Tif,
        Quantity = request.Quantity,
        LimitPrice = request.LimitPrice,
        CommissionRate = options.Value.CommissionRateFor(instrument.Market),
        Status = OrderStatuses.Open,
        CreatedAt = now,
        UpdatedAt = now,
        ExpiresAt = ExpiryFor(request.Tif, instrument.Market, now),
    };

    private DateTimeOffset ExpiryFor(string tif, string market, DateTimeOffset now)
    {
        if (tif == TimesInForce.Gtc)
        {
            return now + GtcLifetime;
        }

        var calendar = sessions.For(market);
        return calendar.SessionEnd(calendar.SessionDate(now));
    }

    private StoredResponse Accept(PaperOrder order, DateTimeOffset now)
    {
        Outbox.Add(db, order, OrderEvents.Accepted, now);
        return new StoredResponse(StatusCodes.Status201Created, Responses.Json(order));
    }

    private StoredResponse Reject(PaperOrder order, Rejection rejection, DateTimeOffset now)
    {
        order.Status = OrderStatuses.Rejected;
        order.RejectCode = rejection.Code;
        order.ExpiresAt = null;
        Outbox.Add(db, order, OrderEvents.Rejected, now);
        const int status = StatusCodes.Status422UnprocessableEntity;
        return new StoredResponse(status, Responses.Json(new OrderProblem(rejection.Title, status, rejection.Code, order.Id)));
    }

    private static MarketCheck Refuse(string code, string title) => new(new Rejection(code, title), 0);
}
