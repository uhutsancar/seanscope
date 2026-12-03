extern alias worker;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using StackExchange.Redis;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.IntegrationTests.Infrastructure;
using worker::Terminal.MarketWorker.Providers.Alpaca;
using worker::Terminal.MarketWorker.Providers.Apinoktam;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>apinoktam refresh rules (one process): merging, budget, circuit and payload checks, against the fake provider server.</summary>
public sealed class ApinoktamRefreshTests(ApiFixture api) : IAsyncLifetime
{
    private FakeProviderServer server = null!;

    public async ValueTask InitializeAsync() => server = await FakeProviderServer.StartAsync();

    public async ValueTask DisposeAsync() => await server.DisposeAsync();

    [Fact]
    public async Task Ten_concurrent_refreshes_on_two_workers_make_one_provider_request()
    {
        var scope = await NewScopeAsync();
        server.Apinoktam = async context =>
        {
            await Task.Delay(TimeSpan.FromSeconds(1), context.RequestAborted);
            await FakeProviderServer.ServeFixtureAsync(context, "apinoktam-bist.json");
        };
        using var first = ProviderHost.Build(api, server, scope);
        using var second = ProviderHost.Build(api, server, scope);
        var refreshers = new[] { first, second }.Select(h => h.Services.GetRequiredService<ApinoktamRefresher>()).ToList();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var refreshes = Enumerable.Range(0, 10).Select(async i =>
        {
            await start.Task;
            return await refreshers[i % 2].RefreshAsync(TestContext.Current.CancellationToken);
        }).ToList();
        start.SetResult();
        var results = await Task.WhenAll(refreshes);

        server.RestRequests("/v1/bist").ShouldBe(1);
        results.Count(r => r == RefreshResult.Refreshed).ShouldBe(1);
        results.ShouldAllBe(r => r == RefreshResult.Refreshed || r == RefreshResult.Coalesced || r == RefreshResult.Fresh);
        (await ProviderHost.UsedAsync(api.ConnectionString, "apinoktam", scope)).ShouldBe(1);

        var thyao = await InstrumentIdAsync("BIST:THYAO");
        var quote = await Redis().HashGetAllAsync(RedisKeys.Quote(Feeds.ApinoktamSnapshot, thyao));
        quote.Single(e => e.Name == "last").Value.ToString().ShouldBe("314");
        (await ProviderHost.ScalarAsync(api.ConnectionString, "SELECT count(*) FROM market.price_samples WHERE instrument_id = $1", thyao)).ShouldNotBe(0L);
    }

    [Fact]
    public async Task A_timeout_spends_one_right_is_not_retried_and_records_the_failure()
    {
        var scope = await NewScopeAsync();
        server.Apinoktam = async context => await Task.Delay(TimeSpan.FromSeconds(30), context.RequestAborted);
        using var host = ProviderHost.Build(api, server, scope);

        var result = await host.Services.GetRequiredService<ApinoktamRefresher>().RefreshAsync(TestContext.Current.CancellationToken);

        result.ShouldBe(RefreshResult.Failed);
        server.RestRequests().ShouldBe(1);
        (await ProviderHost.UsedAsync(api.ConnectionString, "apinoktam", scope)).ShouldBe(1);
        (await StateAsync(scope)).ShouldBe("failed/timeout");
    }

    [Fact]
    public async Task Rate_limited_opens_a_15_minute_circuit_that_sends_nothing()
    {
        var scope = await NewScopeAsync();
        server.Apinoktam = context => Status(context, StatusCodes.Status429TooManyRequests);
        using var host = ProviderHost.Build(api, server, scope);
        var refresher = host.Services.GetRequiredService<ApinoktamRefresher>();

        (await refresher.RefreshAsync(TestContext.Current.CancellationToken)).ShouldBe(RefreshResult.Failed);
        (await refresher.RefreshAsync(TestContext.Current.CancellationToken)).ShouldBe(RefreshResult.Blocked);

        server.RestRequests().ShouldBe(1);
        (await ProviderHost.UsedAsync(api.ConnectionString, "apinoktam", scope)).ShouldBe(1);
        (await StateAsync(scope)).ShouldBe("circuit_open/rate_limited");
        var blockedFor = (DateTime)(await ProviderHost.ScalarAsync(api.ConnectionString,
            "SELECT blocked_until FROM market.provider_states WHERE provider = 'apinoktam' AND scope = $1", scope))! - DateTime.UtcNow;
        blockedFor.ShouldBeInRange(TimeSpan.FromMinutes(14), TimeSpan.FromMinutes(15));

        // Once the 15 minutes have passed, a manual refresh may ask again.
        await ProviderHost.ScalarAsync(api.ConnectionString,
            "UPDATE market.provider_states SET blocked_until = now() - interval '1 second' WHERE provider = 'apinoktam' AND scope = $1", scope);
        await refresher.RefreshAsync(TestContext.Current.CancellationToken);
        server.RestRequests().ShouldBe(2);
    }

    [Fact]
    public async Task An_invalid_key_disables_refreshes_until_the_state_is_reset()
    {
        var scope = await NewScopeAsync();
        server.Apinoktam = context => Status(context, StatusCodes.Status401Unauthorized);
        using var host = ProviderHost.Build(api, server, scope);
        var refresher = host.Services.GetRequiredService<ApinoktamRefresher>();

        (await refresher.RefreshAsync(TestContext.Current.CancellationToken)).ShouldBe(RefreshResult.Failed);
        (await refresher.RefreshAsync(TestContext.Current.CancellationToken)).ShouldBe(RefreshResult.Blocked);
        await ProviderHost.ScalarAsync(api.ConnectionString,
            "UPDATE market.provider_states SET blocked_until = now() - interval '1 day' WHERE provider = 'apinoktam' AND scope = $1", scope);
        (await refresher.RefreshAsync(TestContext.Current.CancellationToken)).ShouldBe(RefreshResult.Blocked);

        server.RestRequests().ShouldBe(1);
        (await StateAsync(scope)).ShouldBe("disabled/invalid_key");
    }

    [Fact]
    public async Task A_redirect_is_not_followed()
    {
        var scope = await NewScopeAsync();
        server.Apinoktam = context =>
        {
            context.Response.StatusCode = StatusCodes.Status302Found;
            context.Response.Headers.Location = "https://api.apinoktam.erenozdemir.com.tr/v1/bist-moved";
            return Task.CompletedTask;
        };
        using var host = ProviderHost.Build(api, server, scope);

        var result = await host.Services.GetRequiredService<ApinoktamRefresher>().RefreshAsync(TestContext.Current.CancellationToken);

        result.ShouldBe(RefreshResult.Failed);
        server.Requests.Count.ShouldBe(1);
        (await StateAsync(scope)).ShouldBe("failed/http_302");
    }

    [Fact]
    public async Task A_payload_outside_the_schema_fails_the_refresh_without_writing_data()
    {
        var scope = await NewScopeAsync();
        server.Apinoktam = context => context.Response.WriteAsync("""{"rows":[]}""");
        using var host = ProviderHost.Build(api, server, scope);
        var refresher = host.Services.GetRequiredService<ApinoktamRefresher>();

        (await refresher.RefreshAsync(TestContext.Current.CancellationToken)).ShouldBe(RefreshResult.Failed);
        (await StateAsync(scope)).ShouldBe("failed/invalid_payload");

        // The shape that broke the first live refresh: a data array whose items all miss the expected fields.
        server.Apinoktam = context => context.Response.WriteAsync("""{"data":[{"symbol":"THYAO","last":314}]}""");
        (await refresher.RefreshAsync(TestContext.Current.CancellationToken)).ShouldBe(RefreshResult.Failed);
        (await StateAsync(scope)).ShouldBe("failed/invalid_payload");
        (await ProviderHost.ScalarAsync(api.ConnectionString,
            "SELECT last_success_at IS NULL FROM market.provider_states WHERE provider = 'apinoktam' AND scope = $1", scope)).ShouldBe(true);
    }

    [Fact]
    public async Task Provider_keys_never_reach_the_log()
    {
        var logs = new CapturedLogs();
        var scope = await NewScopeAsync();
        await ProviderHost.SetBudgetAsync(api.ConnectionString, "alpaca", scope, 500, 0);
        using var host = ProviderHost.Build(api, server, scope, logs);
        await host.Services.GetRequiredService<ApinoktamRefresher>().RefreshAsync(TestContext.Current.CancellationToken);
        await host.Services.GetRequiredService<AlpacaBackfill>().RunAsync(
            new BackfillRequest(["AAPL"], BarIntervals.OneDay, DateTimeOffset.UtcNow.AddDays(-3), DateTimeOffset.UtcNow), null, null, TestContext.Current.CancellationToken);

        server.Requests.ShouldContain(r => r.Headers.GetValueOrDefault("x-api-key") == FakeKeys.Apinoktam);
        server.Requests.ShouldContain(r => r.Headers.GetValueOrDefault("APCA-API-SECRET-KEY") == FakeKeys.AlpacaSecret);
        var text = string.Join('\n', logs.Snapshot());
        text.ShouldContain("x-api-key");
        text.ShouldNotContain(FakeKeys.Apinoktam);
        text.ShouldNotContain(FakeKeys.AlpacaKeyId);
        text.ShouldNotContain(FakeKeys.AlpacaSecret);
    }

    private async Task<string> NewScopeAsync()
    {
        var scope = ProviderHost.NewScope();
        await ProviderHost.SetBudgetAsync(api.ConnectionString, "apinoktam", scope, 500, 0);
        return scope;
    }

    private async Task<string> StateAsync(string scope) =>
        (string)(await ProviderHost.ScalarAsync(api.ConnectionString,
            "SELECT status || '/' || coalesce(reason, '') FROM market.provider_states WHERE provider = 'apinoktam' AND scope = $1", scope))!;

    private async Task<Guid> InstrumentIdAsync(string code) =>
        (Guid)(await ProviderHost.ScalarAsync(api.ConnectionString, "SELECT id FROM market.instruments WHERE code = $1", code))!;

    private IDatabase Redis() => api.Factory.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();

    private static Task Status(HttpContext context, int status)
    {
        context.Response.StatusCode = status;
        return Task.CompletedTask;
    }
}
