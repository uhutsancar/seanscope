using System.Text.Json;
using System.Text.Json.Serialization;
using Terminal.Hosting.Telemetry;
using Terminal.Modules.PaperTrading.Data;

namespace Terminal.Modules.PaperTrading.Messaging;

public static class PaperTopics
{
    public const string Orders = "paper.orders.v1";
}

/// <summary>An account event on paper.orders.v1. It only says "this order changed"; balances and orders are re-read over HTTP.</summary>
public sealed record OrderEventMessage(Guid EventId, string EventType, Guid AccountId, Guid OrderId, string Status, DateTimeOffset OccurredAt);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(OrderEventMessage))]
internal sealed partial class PaperJsonContext : JsonSerializerContext;

internal static class Outbox
{
    public const string AccountAggregate = "paper_account";

    /// <summary>Queued in the caller's transaction; the relay publishes it after commit, keyed by account.</summary>
    public static void Add(PaperDb db, PaperOrder order, string eventType, DateTimeOffset now)
    {
        var eventId = Guid.CreateVersion7(now);
        var message = new OrderEventMessage(eventId, eventType, order.AccountId, order.Id, order.Status, now);
        db.Outbox.Add(new OutboxMessage
        {
            Id = eventId,
            AggregateType = AccountAggregate,
            AggregateId = order.AccountId,
            EventType = eventType,
            Payload = JsonSerializer.Serialize(message, PaperJsonContext.Default.OrderEventMessage),
            CreatedAt = now,
            TraceParent = MessagingTrace.CurrentTraceParent(),
        });
    }
}
