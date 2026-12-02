using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Terminal.Api.Database;
using Terminal.IntegrationTests.Infrastructure;
using Xunit;

namespace Terminal.IntegrationTests;

public sealed class MigrationTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migrate_applies_everything_once_and_is_a_no_op_the_second_time()
    {
        var connectionString = await api.CreateEmptyDatabaseAsync(Ct);
        await using var factory = new TerminalApiFactory(connectionString, api.Messaging);

        var first = await ModuleMigrator.MigrateAsync(factory.Services, NullLogger.Instance, Ct);
        var second = await ModuleMigrator.MigrateAsync(factory.Services, NullLogger.Instance, Ct);

        first.ShouldBeGreaterThan(0);
        second.ShouldBe(0);
    }
}
