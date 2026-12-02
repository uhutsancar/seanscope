namespace Terminal.IntegrationTests.Infrastructure;

/// <summary>A clock stopped at one instant, for code that only reads "now".</summary>
public sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
