using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Terminal.Modules.PaperTrading.Data;

namespace Terminal.Modules.PaperTrading;

// Amounts travel as invariant strings so the browser never rounds them through a double.
public sealed record OrderResponse(
    Guid Id,
    Guid InstrumentId,
    string Side,
    string Type,
    string Tif,
    string Quantity,
    string? LimitPrice,
    string FilledQuantity,
    string? AvgFillPrice,
    string ReservedAmount,
    string Currency,
    string Status,
    string? RejectCode,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ExpiresAt);

public sealed record FillResponse(
    Guid Id,
    Guid OrderId,
    Guid InstrumentId,
    string Side,
    string Quantity,
    string Price,
    string Commission,
    DateTimeOffset OccurredAt);

public sealed record PositionResponse(Guid InstrumentId, string Quantity, string ReservedQuantity, string AvailableQuantity, string AvgCost, string Currency);

public sealed record BalanceResponse(string Currency, string Balance, string Reserved, string Available);

public sealed record AccountResponse(Guid Id, DateTimeOffset CreatedAt, IReadOnlyDictionary<string, string> CommissionRates);

/// <summary>The body of a refused order: the problem fields plus the id of the Rejected order kept in history.</summary>
public sealed record OrderProblem(string Title, int Status, string Code, Guid OrderId);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(OrderResponse))]
[JsonSerializable(typeof(OrderProblem))]
internal sealed partial class PaperResponseJson : JsonSerializerContext;

internal static class Amount
{
    public static string Text(decimal value) => value.ToString("0.########", CultureInfo.InvariantCulture);

    public static string? Text(decimal? value) => value is { } some ? Text(some) : null;
}

internal static class Responses
{
    public static OrderResponse ToResponse(PaperOrder o) => new(
        o.Id,
        o.InstrumentId,
        o.Side,
        o.Type,
        o.Tif,
        Amount.Text(o.Quantity),
        Amount.Text(o.LimitPrice),
        Amount.Text(o.FilledQuantity),
        Amount.Text(o.AvgFillPrice),
        Amount.Text(o.ReservedAmount),
        o.Currency,
        o.Status,
        o.RejectCode,
        o.CreatedAt,
        o.UpdatedAt,
        o.ExpiresAt);

    public static string Json(PaperOrder order) => JsonSerializer.Serialize(ToResponse(order), PaperResponseJson.Default.OrderResponse);

    public static string Json(OrderProblem problem) => JsonSerializer.Serialize(problem, PaperResponseJson.Default.OrderProblem);
}
