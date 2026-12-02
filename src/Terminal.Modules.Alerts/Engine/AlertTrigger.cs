using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Terminal.Hosting;
using Terminal.Modules.Alerts.Data;
using Terminal.Modules.Alerts.Messaging;

namespace Terminal.Modules.Alerts.Engine;

/// <summary>
/// plan-06 §1 single trigger: one transaction holds the inbox row, the alert_events insert, the alert update and the
/// AlertTriggered outbox row. The alert row is locked and re-evaluated from the database, so the engine's memory
/// only decides what to look at, never the outcome. A redelivered quote hits the inbox and changes nothing.
/// </summary>
internal sealed class AlertTrigger(IServiceScopeFactory scopes)
{
    public const string Consumer = "alerts-engine";
    public const string TriggeredEvent = "AlertTriggered";

    /// <summary>Returns the alert as stored afterwards, or null when it no longer exists.</summary>
    public async Task<AlertState?> ApplyAsync(Guid alertId, Guid quoteEventId, decimal price, DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AlertsDb>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var alert = await db.Alerts.FromSql($"SELECT * FROM alerts.price_alerts WHERE id = {alertId} FOR UPDATE").SingleOrDefaultAsync(cancellationToken);
        if (alert is null)
        {
            return null;
        }

        var current = AlertStore.ToState(alert);
        var eventId = DeterministicId.From(alertId, quoteEventId);
        var outcome = CrossingRules.Evaluate(current, price, at);
        if (!outcome.Changes(current) || !await TryRecordInboxAsync(db, eventId, at, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            return current;
        }

        alert.LastSide = outcome.Side;
        alert.State = outcome.State;
        alert.Version++;
        alert.UpdatedAt = at;
        if (outcome.Triggered)
        {
            alert.LastTriggeredAt = at;
            db.Events.Add(new AlertEvent { Id = eventId, AlertId = alertId, TriggerEventId = quoteEventId, Price = price, TriggeredAt = at });
            db.Outbox.Add(Outbox(alert, eventId, price, at));
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return AlertStore.ToState(alert);
    }

    private static async Task<bool> TryRecordInboxAsync(AlertsDb db, Guid eventId, DateTimeOffset at, CancellationToken cancellationToken) =>
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO alerts.inbox (consumer, event_id, processed_at) VALUES ({Consumer}, {eventId}, {at}) ON CONFLICT DO NOTHING",
            cancellationToken) == 1;

    private static AlertOutboxMessage Outbox(PriceAlert alert, Guid eventId, decimal price, DateTimeOffset at)
    {
        var message = new AlertTriggeredMessage(eventId, alert.Id, alert.UserId, alert.InstrumentId, alert.Condition, alert.Threshold, price, at);
        return new AlertOutboxMessage
        {
            Id = eventId,
            AggregateId = alert.UserId,
            EventType = TriggeredEvent,
            Payload = JsonSerializer.Serialize(message, AlertJsonContext.Default.AlertTriggeredMessage),
            CreatedAt = at,
        };
    }
}
