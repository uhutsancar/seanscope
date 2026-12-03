using Microsoft.EntityFrameworkCore;

namespace Terminal.Modules.PaperTrading.Data;

internal sealed class PaperAccount
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

internal sealed class CashBalance
{
    public Guid AccountId { get; init; }
    public required string Currency { get; init; }
    public decimal Balance { get; set; }
    public decimal Reserved { get; set; }
    public long Version { get; set; }
}

internal sealed class Position
{
    public Guid AccountId { get; init; }
    public Guid InstrumentId { get; init; }
    public decimal Quantity { get; set; }
    public decimal ReservedQuantity { get; set; }
    public decimal AvgCost { get; set; }
    public required string Currency { get; init; }
    public long Version { get; set; }
}

/// <summary>
/// Market, currency and commission rate are copied from the catalogue and the options at acceptance: the fill
/// path never asks another module, and a later rate change cannot make an existing reserve too small.
/// </summary>
internal sealed class PaperOrder
{
    public Guid Id { get; init; }
    public Guid AccountId { get; init; }
    public Guid InstrumentId { get; init; }
    public required string Market { get; init; }
    public required string Currency { get; init; }
    public required string Side { get; init; }
    public required string Type { get; init; }
    public required string Tif { get; init; }
    public decimal Quantity { get; init; }
    public decimal? LimitPrice { get; init; }
    public decimal CommissionRate { get; init; }
    public decimal FilledQuantity { get; set; }
    public decimal? AvgFillPrice { get; set; }
    public decimal ReservedAmount { get; set; }
    public required string Status { get; set; }
    public string? RejectCode { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public long Version { get; set; }

    public decimal Remaining => Quantity - FilledQuantity;
}

internal sealed class Fill
{
    public Guid Id { get; init; }
    public Guid ExecutionId { get; init; }
    public Guid OrderId { get; init; }
    public Guid AccountId { get; init; }
    public Guid InstrumentId { get; init; }
    public required string Side { get; init; }
    public decimal Quantity { get; init; }
    public decimal Price { get; init; }
    public decimal Commission { get; init; }
    public Guid QuoteEventId { get; init; }
    public long QuoteSeq { get; init; }
    public DateTimeOffset OccurredAt { get; init; }
}

/// <summary>Append-only: rows are never updated or deleted.</summary>
internal sealed class LedgerEntry
{
    public Guid Id { get; init; }
    public Guid AccountId { get; init; }
    public required string Currency { get; init; }
    public decimal Amount { get; init; }
    public required string Kind { get; init; }
    public Guid? OrderId { get; init; }
    public Guid? FillId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

internal sealed class IdempotencyRequest
{
    public Guid AccountId { get; init; }
    public required string Operation { get; init; }
    public Guid IdempotencyKey { get; init; }
    public required string RequestHash { get; init; }
    public int? ResponseStatus { get; init; }
    public string? ResponseBody { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

internal sealed class OutboxMessage
{
    public Guid Id { get; init; }
    public required string AggregateType { get; init; }
    public Guid AggregateId { get; init; }
    public required string EventType { get; init; }
    public required string Payload { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? PublishedAt { get; init; }

    /// <summary>W3C traceparent of the request that wrote the row; the relay carries it to Kafka.</summary>
    public string? TraceParent { get; init; }
}

internal sealed class InboxEntry
{
    public required string Consumer { get; init; }
    public Guid EventId { get; init; }
    public DateTimeOffset ProcessedAt { get; init; }
}

/// <summary>How far a periodic job has got, shared by every instance that may run it.</summary>
internal sealed class JobWatermark
{
    public required string Name { get; init; }
    public DateTimeOffset CheckedUntil { get; set; }
}

internal static class LedgerExtensions
{
    public static void AddEntry(this DbSet<LedgerEntry> ledger, PaperOrder order, decimal amount, string kind, Guid? fillId, DateTimeOffset now) =>
        ledger.Add(new LedgerEntry
        {
            Id = Guid.CreateVersion7(now),
            AccountId = order.AccountId,
            Currency = order.Currency,
            Amount = amount,
            Kind = kind,
            OrderId = order.Id,
            FillId = fillId,
            CreatedAt = now,
        });
}
