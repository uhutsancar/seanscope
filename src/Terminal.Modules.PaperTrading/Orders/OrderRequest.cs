using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Terminal.Modules.PaperTrading.Data;

namespace Terminal.Modules.PaperTrading.Orders;

public sealed record PlaceOrderRequest(Guid? InstrumentId, string? Side, string? Type, string? Tif, decimal? Quantity, decimal? LimitPrice);

internal sealed record NormalizedOrder(Guid InstrumentId, string Side, string Type, string Tif, decimal Quantity, decimal? LimitPrice)
{
    /// <summary>
    /// SHA-256 over the fields in a fixed order, decimals in canonical form (250.10 and 250.1 are the same request),
    /// so a retry of the same ticket always matches and any edit never does.
    /// </summary>
    public string Hash()
    {
        var canonical = string.Join(
            '|',
            InstrumentId.ToString("D"),
            Side,
            Type,
            Tif,
            Canonical(Quantity),
            LimitPrice is { } limit ? Canonical(limit) : "");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static string Canonical(decimal value) => value.ToString("0.############################", CultureInfo.InvariantCulture);
}

internal static class OrderRequestRules
{
    public const decimal MaxQuantity = 10_000_000m;

    public static NormalizedOrder? Normalize(PlaceOrderRequest request, Dictionary<string, string[]> errors)
    {
        var side = Word(request.Side);
        var type = Word(request.Type);
        var tif = Word(request.Tif) ?? TimesInForce.Day;
        Require(errors, "instrumentId", request.InstrumentId is not null, "Enstrüman seçilmeli.");
        Require(errors, "side", side is OrderSides.Buy or OrderSides.Sell, "Yön buy veya sell olmalı.");
        Require(errors, "type", type is OrderTypes.Market or OrderTypes.Limit, "Tip market veya limit olmalı.");
        Require(errors, "tif", tif is TimesInForce.Day or TimesInForce.Gtc, "Geçerlilik day veya gtc olmalı.");
        Require(
            errors,
            "quantity",
            request.Quantity is { } quantity && quantity > 0 && quantity <= MaxQuantity && quantity == decimal.Truncate(quantity),
            $"Adet 1 ile {MaxQuantity:0} arasında tam sayı olmalı.");
        if (type == OrderTypes.Limit)
        {
            Require(errors, "limitPrice", request.LimitPrice is > 0, "Limit emirde pozitif bir fiyat girilmeli.");
        }
        else if (type == OrderTypes.Market)
        {
            Require(errors, "limitPrice", request.LimitPrice is null, "Piyasa emrinde limit fiyat gönderilmez.");
        }

        return errors.Count > 0
            ? null
            : new NormalizedOrder(request.InstrumentId!.Value, side!, type!, tif, request.Quantity!.Value, request.LimitPrice);
    }

    private static string? Word(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();

    private static void Require(Dictionary<string, string[]> errors, string field, bool valid, string message)
    {
        if (!valid)
        {
            errors[field] = [message];
        }
    }
}
