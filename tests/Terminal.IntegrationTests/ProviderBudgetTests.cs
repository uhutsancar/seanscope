extern alias worker;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Terminal.Api.Database;
using Terminal.IntegrationTests.Infrastructure;
using Terminal.Modules.MarketRead;
using Terminal.Modules.MarketRead.Providers;
using worker::Terminal.MarketWorker.Providers;
using worker::Terminal.MarketWorker.Providers.Apinoktam;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>plan-05 acceptance 1, 2 and 8: the 500-request total holds across workers, restarts and migrations.</summary>
public sealed class ProviderBudgetTests(ApiFixture api) : IAsyncLifetime
{
    private FakeProviderServer server = null!;

    public async ValueTask InitializeAsync() => server = await FakeProviderServer.StartAsync();

    public async ValueTask DisposeAsync() => await server.DisposeAsync();

    [Fact]
    public async Task Two_workers_racing_for_the_last_right_send_exactly_one_request()
    {
        var scope = ProviderHost.NewScope();
        await ProviderHost.SetBudgetAsync(api.ConnectionString, "apinoktam", scope, limit: 500, used: 499);
        using var first = ProviderHost.Build(api, server, scope);
        using var second = ProviderHost.Build(api, server, scope);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<string> SendAsync(IServiceProvider services)
        {
            using var client = services.GetRequiredService<IHttpClientFactory>().CreateClient(ProviderClients.Apinoktam);
            using var request = new HttpRequestMessage(HttpMethod.Get, "v1/bist");
            await start.Task;
            try
            {
                using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
                return "acquired";
            }
            catch (ProviderBudgetExhaustedException)
            {
                return "exhausted";
            }
        }

        var racing = new[] { SendAsync(first.Services), SendAsync(second.Services) };
        start.SetResult();
        var outcomes = await Task.WhenAll(racing);

        outcomes.Order().ShouldBe(["acquired", "exhausted"]);
        server.RestRequests("/v1/bist").ShouldBe(1);
        (await ProviderHost.UsedAsync(api.ConnectionString, "apinoktam", scope)).ShouldBe(500);
    }

    [Fact]
    public async Task A_used_up_budget_stays_used_up_after_a_restart_and_sends_nothing()
    {
        var scope = ProviderHost.NewScope();
        await ProviderHost.SetBudgetAsync(api.ConnectionString, "apinoktam", scope, limit: 500, used: 500);
        using (var restarted = ProviderHost.Build(api, server, scope))
        {
            var result = await restarted.Services.GetRequiredService<ApinoktamRefresher>().RefreshAsync(TestContext.Current.CancellationToken);
            result.ShouldBe(RefreshResult.Failed);
        }

        server.RestRequests().ShouldBe(0);
        (await ProviderHost.UsedAsync(api.ConnectionString, "apinoktam", scope)).ShouldBe(500);
        (await ProviderHost.ScalarAsync(api.ConnectionString, "SELECT reason FROM market.provider_states WHERE provider = 'apinoktam' AND scope = $1", scope))
            .ShouldBe("budget_exhausted");
    }

    [Fact]
    public async Task Running_the_budget_migration_again_never_touches_an_existing_counter()
    {
        const string SeedMigration = "20261128100758_SeedProviderBudgets";
        await ProviderHost.ScalarAsync(api.ConnectionString, "UPDATE market.provider_budgets SET used_requests = 500 WHERE provider = 'alpaca' AND scope = 'live'");
        try
        {
            // The history row is what makes EF skip a migration: without it the seed runs again, as on a fresh deploy.
            await ProviderHost.ScalarAsync(api.ConnectionString, "DELETE FROM market.__ef_migrations_history WHERE migration_id = $1", SeedMigration);
            await ModuleMigrator.MigrateAsync(api.Factory.Services, NullLogger.Instance, TestContext.Current.CancellationToken);

            (await ProviderHost.ScalarAsync(api.ConnectionString, "SELECT count(*) FROM market.__ef_migrations_history WHERE migration_id = $1", SeedMigration)).ShouldBe(1L);
            (await ProviderHost.UsedAsync(api.ConnectionString, "alpaca", "live")).ShouldBe(500);
            (await ProviderHost.UsedAsync(api.ConnectionString, "apinoktam", "live")).ShouldBe(0);
        }
        finally
        {
            await ProviderHost.ScalarAsync(api.ConnectionString, "UPDATE market.provider_budgets SET used_requests = 0 WHERE provider = 'alpaca' AND scope = 'live'");
        }
    }

    [Fact]
    public async Task Only_the_admin_command_changes_a_limit_and_never_below_what_was_used()
    {
        await ProviderHost.ScalarAsync(api.ConnectionString, "UPDATE market.provider_budgets SET used_requests = 7 WHERE provider = 'apinoktam' AND scope = 'live'");
        try
        {
            var raised = await MarketReadModule.SetBudgetLimitAsync(api.Factory.Services, "apinoktam", 600, TestContext.Current.CancellationToken);
            raised.ShouldBe(new BudgetChange("apinoktam", "live", 500, 600, 7));
            (await MarketReadModule.SetBudgetLimitAsync(api.Factory.Services, "apinoktam", 6, TestContext.Current.CancellationToken)).ShouldBeNull();
            (await MarketReadModule.SetBudgetLimitAsync(api.Factory.Services, "nobody", 600, TestContext.Current.CancellationToken)).ShouldBeNull();
        }
        finally
        {
            await ProviderHost.ScalarAsync(api.ConnectionString, "UPDATE market.provider_budgets SET used_requests = 0, request_limit = 500 WHERE provider = 'apinoktam' AND scope = 'live'");
        }
    }

    [Fact]
    public async Task No_request_leaves_while_the_budget_table_cannot_be_reached()
    {
        using var host = ProviderHost.Build(api, server, ProviderHost.NewScope(), connectionString: TerminalApiFactory.UnreachableDatabase);
        using var client = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient(ProviderClients.Apinoktam);

        await Should.ThrowAsync<ProviderBudgetUnavailableException>(() => client.GetAsync("v1/bist", TestContext.Current.CancellationToken));
        server.RestRequests().ShouldBe(0);
    }
}
