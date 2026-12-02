using Npgsql;
using Shouldly;
using Terminal.Hosting;
using Xunit;

namespace Terminal.UnitTests;

public sealed class TransientRetryTests
{
    [Fact]
    public void A_database_timeout_wrapped_by_the_ef_execution_strategy_is_transient()
    {
        var wrapped = new InvalidOperationException(
            "An exception has been raised that is likely due to a transient failure.",
            new NpgsqlException("The operation has timed out", new TimeoutException()));

        TransientRetry.IsTransient(wrapped).ShouldBeTrue();
    }

    [Fact]
    public void A_plain_bug_still_stops_the_host()
    {
        TransientRetry.IsTransient(new InvalidOperationException("bug")).ShouldBeFalse();
        TransientRetry.IsTransient(new InvalidOperationException("bug", new ArgumentException("inner"))).ShouldBeFalse();
    }
}
