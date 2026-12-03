namespace Terminal.IntegrationTests.Infrastructure;

/// <summary>A clock stopped at one instant, for code that only reads "now".</summary>
public sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

/// <summary>The system clock moved forward by hand, for code that compares "now" with a stored time; timers stay real.</summary>
public sealed class OffsetTime : TimeProvider
{
    private long offsetTicks;

    public void Advance(TimeSpan by) => Interlocked.Add(ref offsetTicks, by.Ticks);

    public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + TimeSpan.FromTicks(Interlocked.Read(ref offsetTicks));
}
