extern alias worker;

using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using Shouldly;
using Terminal.IntegrationTests.Infrastructure;
using Terminal.Modules.Identity;
using Terminal.Modules.MarketRead.Live;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>
/// plan-05 acceptance 3 across processes (two API and two worker instances), 4 as the user sees it, and 9: in live
/// mode with fake keys, starting, health checks, opening charts and reconnecting send no provider request at all.
/// </summary>
[Collection(LiveProviders.Name)]
public sealed class ProviderCommandTests(ApiFixture api) : IAsyncLifetime
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(45);
    private static readonly string[] QuoteAndBar = ["quote", "bar"];
    private static readonly Dictionary<string, string?> BistOnly = new() { ["Market:Us:Provider"] = "synthetic" };
    private FakeProviderServer server = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => server = await FakeProviderServer.StartAsync();

    public async ValueTask DisposeAsync() => await server.DisposeAsync();

    [Fact]
    public async Task Ten_refresh_commands_through_two_apis_and_two_workers_make_one_provider_request()
    {
        var scope = ProviderHost.NewScope();
        await ProviderHost.SetBudgetAsync(api.ConnectionString, "apinoktam", scope, 500, 0);
        server.Apinoktam = async context =>
        {
            await Task.Delay(TimeSpan.FromSeconds(1), context.RequestAborted);
            await FakeProviderServer.ServeFixtureAsync(context, "apinoktam-bist.json");
        };
        await using var apiA = LiveApi.Create(api, scope, "apinoktam", "synthetic");
        await using var apiB = LiveApi.Create(api, scope, "apinoktam", "synthetic");
        var logs = new[] { new CapturedLogs(), new CapturedLogs() };
        using var workerA = ProviderHost.Build(api, server, scope, logs[0], settings: BistOnly);
        using var workerB = ProviderHost.Build(api, server, scope, logs[1], settings: BistOnly);
        await Task.WhenAll(workerA.StartAsync(Ct), workerB.StartAsync(Ct));

        var user = TestUser.CreateUnique();
        var plain = await LiveApi.SignInAsync(apiA, user, register: true, Ct);
        using (var notAdmin = apiA.CreateSession(LiveApi.NextIp(), plain))
        using (var refused = await notAdmin.PostAsync("/api/admin/providers/apinoktam/refresh", null, Ct))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        (await IdentityModule.GrantAdminAsync(apiA.Services, user.Email, Ct)).ShouldBeTrue();
        var sessions = new[]
        {
            apiA.CreateSession(LiveApi.NextIp(), await LiveApi.SignInAsync(apiA, user, register: false, Ct)),
            apiB.CreateSession(LiveApi.NextIp(), await LiveApi.SignInAsync(apiB, user, register: false, Ct)),
        };
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var posts = Enumerable.Range(0, 10).Select(async i =>
        {
            await start.Task;
            using var response = await sessions[i % 2].PostAsync("/api/admin/providers/apinoktam/refresh", null, Ct);
            return response.StatusCode;
        }).ToList();
        start.SetResult();

        (await Task.WhenAll(posts)).ShouldAllBe(status => status == HttpStatusCode.Accepted);
        await Until(() => HandledCommands(logs) == 10);
        server.RestRequests("/v1/bist").ShouldBe(1);
        (await ProviderHost.UsedAsync(api.ConnectionString, "apinoktam", scope)).ShouldBe(1);
        foreach (var session in sessions)
        {
            session.Dispose();
        }

        await Task.WhenAll(workerA.StopAsync(Ct), workerB.StopAsync(Ct));
    }

    [Fact]
    public async Task A_timed_out_refresh_shows_as_failed_with_its_reason_and_the_data_time_stays()
    {
        var scope = ProviderHost.NewScope();
        await ProviderHost.SetBudgetAsync(api.ConnectionString, "apinoktam", scope, 500, 0);
        server.Apinoktam = async context => await Task.Delay(TimeSpan.FromSeconds(30), context.RequestAborted);
        await using var liveApi = LiveApi.Create(api, scope, "apinoktam", "synthetic");
        using var worker = ProviderHost.Build(api, server, scope, settings: BistOnly);
        await worker.StartAsync(Ct);
        var user = TestUser.CreateUnique();
        await LiveApi.SignInAsync(liveApi, user, register: true, Ct);
        await IdentityModule.GrantAdminAsync(liveApi.Services, user.Email, Ct);
        using var admin = liveApi.CreateSession(LiveApi.NextIp(), await LiveApi.SignInAsync(liveApi, user, register: false, Ct));

        using (var accepted = await admin.PostAsync("/api/admin/providers/apinoktam/refresh", null, Ct))
        {
            accepted.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }

        var thyao = await ProviderHost.ScalarAsync(api.ConnectionString, "SELECT id FROM market.instruments WHERE code = 'BIST:THYAO'");
        await Until(async () =>
        {
            var quotes = await admin.GetJsonAsync<JsonElement>($"/api/quotes?ids={thyao}", Ct);
            return quotes[0].GetProperty("status").GetString() == DataStatus.Failed;
        });
        var providers = await admin.GetJsonAsync<JsonElement>("/api/providers", Ct);
        var apinoktam = providers.GetProperty("providers").EnumerateArray().Single(p => p.GetProperty("provider").GetString() == "apinoktam");
        apinoktam.GetProperty("reason").GetString().ShouldBe("timeout");
        apinoktam.GetProperty("remaining").GetInt32().ShouldBe(499);
        server.RestRequests().ShouldBe(1);
        await worker.StopAsync(Ct);
    }

    [Fact]
    public async Task Starting_checking_health_opening_charts_and_reconnecting_send_no_provider_request()
    {
        var scope = ProviderHost.NewScope();
        await ProviderHost.SetBudgetAsync(api.ConnectionString, "apinoktam", scope, 500, 0);
        await ProviderHost.SetBudgetAsync(api.ConnectionString, "alpaca", scope, 500, 0);
        var stream = new FakeAlpacaFeed(TimeProvider.System);
        server.Stream = stream.RunAsync;
        await using var liveApi = LiveApi.Create(api, scope, "apinoktam", "alpaca");
        using var worker = ProviderHost.Build(api, server, scope);
        await worker.StartAsync(Ct);
        var cookies = await LiveApi.SignInAsync(liveApi, TestUser.CreateUnique(), register: true, Ct);
        using var session = liveApi.CreateSession(LiveApi.NextIp(), cookies);
        var aapl = await ProviderHost.ScalarAsync(api.ConnectionString, "SELECT id FROM market.instruments WHERE code = 'US:AAPL'");
        var thyao = await ProviderHost.ScalarAsync(api.ConnectionString, "SELECT id FROM market.instruments WHERE code = 'BIST:THYAO'");

        foreach (var path in new[]
        {
            "/health/live", "/health/ready", $"/api/bars?instrumentId={aapl}&interval=1m", $"/api/bars?instrumentId={thyao}&interval=5m",
            $"/api/quotes?ids={aapl},{thyao}", "/api/providers", $"/api/providers/alpaca/backfill-estimate?instrumentId={aapl}&interval=1d",
            $"/api/price-samples?instrumentId={thyao}",
        })
        {
            using var response = await session.GetAsync(path, Ct);
            ((int)response.StatusCode).ShouldBeLessThan(500, path);
        }

        // A connection that drops, then the reconnected one that stays while the live stream picks up the demand.
        await using (var dropped = MarketHubClient.Create(liveApi, cookies))
        {
            await SubscribeAsync(dropped, aapl!, thyao!);
        }

        await using var hub = MarketHubClient.Create(liveApi, cookies);
        await SubscribeAsync(hub, aapl!, thyao!);
        await Until(() => stream.Subscribed.Contains("AAPL"));
        await Task.Delay(TimeSpan.FromSeconds(6), Ct);
        server.RestRequests().ShouldBe(0);
        liveApi.OutboundHttp.Calls.ShouldBe(0);
        await worker.StopAsync(Ct);
    }

    private static async Task SubscribeAsync(HubConnection hub, object us, object bist)
    {
        await hub.StartAsync(Ct);
        await hub.InvokeAsync<SubscribeResult>("Subscribe", (Guid)us, QuoteAndBar, "1m", Ct);
        await hub.InvokeAsync<SubscribeResult>("Subscribe", (Guid)bist, QuoteAndBar, "5m", Ct);
    }

    // A command whose commit a rebalance deferred runs again on the partition's new owner: count each command once.
    private static int HandledCommands(CapturedLogs[] logs) => logs
        .SelectMany(l => l.Snapshot())
        .Where(line => line.StartsWith("command ", StringComparison.Ordinal) && line.Contains(": apinoktam refresh ", StringComparison.Ordinal))
        .Select(line => line[..line.IndexOf(':', StringComparison.Ordinal)])
        .Distinct(StringComparer.Ordinal)
        .Count();

    private static Task Until(Func<bool> condition) => Until(() => Task.FromResult(condition()));

    private static async Task Until(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (!await condition())
        {
            DateTime.UtcNow.ShouldBeLessThan(deadline, "condition not met in time");
            await Task.Delay(TimeSpan.FromMilliseconds(250), Ct);
        }
    }
}
