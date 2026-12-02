namespace Terminal.Modules.PaperTrading.Orders;

internal sealed record BuySettlement(decimal Closed, decimal Trade, decimal Commission, decimal Released)
{
    public decimal Cost => Trade + Commission;
}

internal sealed record SellSettlement(decimal Trade, decimal Commission)
{
    public decimal Proceeds => Trade - Commission;
}

/// <summary>
/// plan-00 §8 money rules. Reserves are kept exact (numeric(28,8)); only the market-buy buffer is rounded, upwards.
/// Commission is rounded down to the kuruş/cent, so a fill can never cost more than the reserve it closes.
/// </summary>
internal static class Settlement
{
    public const decimal MarketBuyBuffer = 1.05m;
    private const int StorageDecimals = 8;
    private const decimal StorageUnit = 100_000_000m;
    private const decimal MinorUnit = 100m;

    public static decimal LimitBuyReserve(decimal quantity, decimal limitPrice, decimal commissionRate) =>
        CeilingToStorage(quantity * limitPrice * (1 + commissionRate));

    public static decimal MarketBuyReserve(decimal quantity, decimal ask, decimal commissionRate) =>
        CeilingToStorage(quantity * ask * MarketBuyBuffer * (1 + commissionRate));

    public static decimal Commission(decimal tradeValue, decimal commissionRate) =>
        Math.Floor(tradeValue * commissionRate * MinorUnit) / MinorUnit;

    /// <summary>
    /// The reserve share of the filled units closes (all of it on the last fill); what the fill does not spend is
    /// released. Null when the price is beyond what the reserve covers: a market buy whose price ran past the 5 % buffer.
    /// </summary>
    public static BuySettlement? Buy(decimal reserved, decimal remaining, decimal quantity, decimal price, decimal commissionRate)
    {
        var closed = quantity == remaining ? reserved : Math.Min(reserved, CeilingToStorage(reserved * quantity / remaining));
        var trade = quantity * price;
        var commission = Commission(trade, commissionRate);
        return trade + commission > closed ? null : new BuySettlement(closed, trade, commission, closed - trade - commission);
    }

    public static SellSettlement Sell(decimal quantity, decimal price, decimal commissionRate)
    {
        var trade = quantity * price;
        return new SellSettlement(trade, Commission(trade, commissionRate));
    }

    public static decimal WeightedAverage(decimal heldQuantity, decimal heldAverage, decimal addedQuantity, decimal addedPrice) =>
        Math.Round(((heldQuantity * heldAverage) + (addedQuantity * addedPrice)) / (heldQuantity + addedQuantity), StorageDecimals, MidpointRounding.AwayFromZero);

    private static decimal CeilingToStorage(decimal value) => Math.Ceiling(value * StorageUnit) / StorageUnit;
}
