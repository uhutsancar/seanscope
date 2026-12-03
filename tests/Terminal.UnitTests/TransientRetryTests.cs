using Microsoft.EntityFrameworkCore;
using Npgsql;
using Shouldly;
using StackExchange.Redis;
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
    public void A_redis_out_of_memory_refusal_is_transient()
    {
        var refused = new RedisServerException(
            RedisErrorKind.OutOfMemory, CommandFlags.None, "OOM command not allowed when used memory > 'maxmemory'.");

        TransientRetry.IsTransient(refused).ShouldBeTrue();
    }

    [Fact]
    public void A_plain_bug_still_stops_the_host()
    {
        TransientRetry.IsTransient(new InvalidOperationException("bug")).ShouldBeFalse();
        TransientRetry.IsTransient(new InvalidOperationException("bug", new ArgumentException("inner"))).ShouldBeFalse();
    }

    [Theory]
    [InlineData(PostgresErrorCodes.UniqueViolation)]
    [InlineData(PostgresErrorCodes.CheckViolation)]
    [InlineData(PostgresErrorCodes.NumericValueOutOfRange)]
    [InlineData(PostgresErrorCodes.ForeignKeyViolation)]
    public void A_statement_postgres_refuses_for_good_is_permanent_not_transient(string sqlState)
    {
        var refused = Refused(sqlState);
        var fromSaveChanges = new DbUpdateException("An error occurred while saving the entity changes.", refused);

        TransientRetry.IsTransient(refused).ShouldBeFalse();
        TransientRetry.IsTransient(fromSaveChanges).ShouldBeFalse();
        ConsumerPolicy.IsPermanent(refused).ShouldBeTrue();
        ConsumerPolicy.IsPermanent(fromSaveChanges).ShouldBeTrue("a refused save is dead-lettered, not retried forever");
    }

    [Theory]
    [InlineData(PostgresErrorCodes.DeadlockDetected)]
    [InlineData(PostgresErrorCodes.SerializationFailure)]
    [InlineData(PostgresErrorCodes.AdminShutdown)]
    [InlineData(PostgresErrorCodes.TooManyConnections)]
    [InlineData(PostgresErrorCodes.UndefinedTable)] // migrations not applied yet: wait, never dead-letter
    [InlineData(PostgresErrorCodes.QueryCanceled)]
    public void A_postgres_failure_a_retry_can_pass_stays_transient(string sqlState)
    {
        var failed = Refused(sqlState);

        TransientRetry.IsTransient(failed).ShouldBeTrue();
        TransientRetry.IsTransient(new DbUpdateException("save failed", failed)).ShouldBeTrue();
        ConsumerPolicy.IsPermanent(failed).ShouldBeFalse();
    }

    [Fact]
    public void A_lost_connection_during_save_changes_is_transient_instead_of_stopping_the_host()
    {
        var lost = new DbUpdateException(
            "An error occurred while saving the entity changes.",
            new NpgsqlException("Exception while reading from stream", new EndOfStreamException()));

        TransientRetry.IsTransient(lost).ShouldBeTrue();
        ConsumerPolicy.IsPermanent(lost).ShouldBeFalse();
    }

    private static PostgresException Refused(string sqlState) => new("refused", "ERROR", "ERROR", sqlState);
}
