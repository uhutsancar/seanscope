using Microsoft.EntityFrameworkCore;
using Terminal.Contracts.Market;
using Terminal.Modules.PaperTrading.Data;

namespace Terminal.Modules.PaperTrading.Fills;

/// <summary>
/// The quote's displayed size per side, less what earlier fills already took from this same quote. A redelivery
/// therefore hands the next order only what the first delivery left. Null size means "unknown": fill the remainder.
/// </summary>
internal sealed class QuoteLiquidity(decimal? ask, decimal? bid)
{
    private decimal? ask = ask;
    private decimal? bid = bid;

    public static async Task<QuoteLiquidity> LoadAsync(PaperDb db, MarketEvent quote, CancellationToken cancellationToken)
    {
        var taken = await db.Fills.AsNoTracking()
            .Where(f => f.QuoteEventId == quote.EventId)
            .GroupBy(f => f.Side)
            .Select(g => new { Side = g.Key, Quantity = g.Sum(f => f.Quantity) })
            .ToListAsync(cancellationToken);
        var liquidity = new QuoteLiquidity(quote.AskSize, quote.BidSize);
        foreach (var side in taken)
        {
            liquidity.Take(side.Side, side.Quantity);
        }

        return liquidity;
    }

    public decimal? For(string side) => side == OrderSides.Buy ? ask : bid;

    public void Take(string side, decimal quantity)
    {
        if (side == OrderSides.Buy)
        {
            ask -= quantity;
        }
        else
        {
            bid -= quantity;
        }
    }
}
