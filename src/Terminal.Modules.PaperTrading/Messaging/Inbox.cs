using Microsoft.EntityFrameworkCore;
using Terminal.Modules.PaperTrading.Data;

namespace Terminal.Modules.PaperTrading.Messaging;

/// <summary>
/// Consumer-side duplicate guard. Called inside the transaction that applies the event: false means the event was
/// already applied, so the caller rolls back and only moves its offset on.
/// </summary>
internal static class Inbox
{
    public static async Task<bool> TryRecordAsync(PaperDb db, string consumer, Guid eventId, DateTimeOffset now, CancellationToken cancellationToken) =>
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO paper.inbox (consumer, event_id, processed_at) VALUES ({consumer}, {eventId}, {now}) ON CONFLICT DO NOTHING",
            cancellationToken) == 1;
}
