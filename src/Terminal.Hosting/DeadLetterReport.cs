namespace Terminal.Hosting;

/// <summary>
/// A flood of identical failures (a second stack writing to the same Kafka) logged one warning per message and buried
/// everything else. The first dead letter of a window is logged as it happens; the rest are counted and summarised
/// once the window has passed. Every message still reaches dlq.v1 and the dead-letter counter.
/// </summary>
public sealed class DeadLetterReport(TimeProvider time)
{
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(30);

    private DateTimeOffset reportedAt = DateTimeOffset.MinValue;
    private long unreported;
    private string lastReason = "";

    public bool ShouldLog(string reason)
    {
        var now = time.GetUtcNow();
        if (unreported == 0 && now - reportedAt >= Window)
        {
            reportedAt = now;
            return true;
        }

        unreported++;
        lastReason = reason;
        return false;
    }

    public (long Count, string LastReason)? TakeSummary(bool closing)
    {
        if (unreported == 0)
        {
            return null;
        }

        var now = time.GetUtcNow();
        if (!closing && now - reportedAt < Window)
        {
            return null;
        }

        var summary = (unreported, lastReason);
        unreported = 0;
        reportedAt = now;
        return summary;
    }
}
