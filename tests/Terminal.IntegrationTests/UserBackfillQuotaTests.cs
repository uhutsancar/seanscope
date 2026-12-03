using System.Net;
using System.Text.Json;
using Shouldly;
using Terminal.IntegrationTests.Infrastructure;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>
/// The users' shares of the provider budget for "load missing history", as an API answers them. No worker runs
/// here: a request counts from the moment it is accepted, so the refusals below come before anything has run.
/// Daily (1d) history is asked for, whose two years always cost one request.
/// </summary>
[Collection(LiveProviders.Name)]
public sealed class UserBackfillQuotaTests(ApiFixture api)
{
    private const string BackfillPath = "/api/providers/alpaca/backfill";
    private const int MaxShare = 100_000;
    private static readonly string[] ThreeSymbols = ["US:KO", "US:PEP", "US:ORCL"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_accepted_request_counts_before_it_runs_so_one_past_the_users_share_is_refused()
    {
        await using var live = await CreateApiAsync(perUser: 2, allUsers: MaxShare);
        using var user = await SignInAsync(live);
        using var other = await SignInAsync(live);

        await ShouldBeAcceptedAsync(user, "US:KO");
        await ShouldBeAcceptedAsync(user, "US:PEP");
        var estimate = await EstimateAsync(user, "US:INTC");
        estimate.GetProperty("available").GetBoolean().ShouldBeFalse();
        estimate.GetProperty("reason").GetString().ShouldBe("user_quota");
        await ShouldBeRefusedAsync(await RequestAsync(user, "US:INTC"), "user_quota");

        await ShouldBeAcceptedAsync(other, "US:INTC");
    }

    [Fact]
    public async Task Many_accounts_each_inside_their_own_share_still_stop_at_the_share_of_all_users()
    {
        var spent = await SpentByAllUsersAsync();
        await using var live = await CreateApiAsync(perUser: 20, allUsers: spent + 2);
        using var first = await SignInAsync(live);
        using var second = await SignInAsync(live);
        using var third = await SignInAsync(live);

        await ShouldBeAcceptedAsync(first, "US:ORCL");
        await ShouldBeAcceptedAsync(second, "US:CRM");
        (await EstimateAsync(third, "US:DIS")).GetProperty("reason").GetString().ShouldBe("shared_quota");
        await ShouldBeRefusedAsync(await RequestAsync(third, "US:DIS"), "shared_quota");
    }

    [Fact]
    public async Task Requests_sent_at_once_cannot_pass_the_share_together()
    {
        await using var live = await CreateApiAsync(perUser: 2, allUsers: MaxShare);
        using var user = await SignInAsync(live);
        var ids = await Task.WhenAll(ThreeSymbols.Select(InstrumentIdAsync));
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = ids.Select(async id =>
        {
            await start.Task;
            using var response = await user.PostAsync(BackfillPath, new { instrumentId = id, interval = "1d" }, Ct);
            return response.StatusCode;
        }).ToList();
        start.SetResult();

        var statuses = await Task.WhenAll(requests);

        statuses.Count(status => status == HttpStatusCode.Accepted).ShouldBe(2);
        statuses.Count(status => status == HttpStatusCode.TooManyRequests).ShouldBe(1);
    }

    private async Task<TerminalApiFactory> CreateApiAsync(int perUser, int allUsers)
    {
        var scope = ProviderHost.NewScope();
        await ProviderHost.SetBudgetAsync(api.ConnectionString, "alpaca", scope, 500, 0);
        return new TerminalApiFactory(api.ConnectionString, api.Messaging, new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            // HTTP only: background engines of a second host would join the shared consumer groups.
            ["Api:Roles"] = "http",
            ["Market:Mode"] = "live",
            ["Market:Bist:Provider"] = "synthetic",
            ["Market:Us:Provider"] = "alpaca",
            ["Market:BudgetScope"] = scope,
            ["UserBackfill:PerUserPerDay"] = perUser.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["UserBackfill:AllUsersPerDay"] = allUsers.ToString(System.Globalization.CultureInfo.InvariantCulture),
        });
    }

    private static async Task<ApiSession> SignInAsync(TerminalApiFactory live)
    {
        var cookies = await LiveApi.SignInAsync(live, TestUser.CreateUnique(), register: true, Ct);
        return live.CreateSession(LiveApi.NextIp(), cookies);
    }

    private async Task<HttpResponseMessage> RequestAsync(ApiSession session, string code) =>
        await session.PostAsync(BackfillPath, new { instrumentId = await InstrumentIdAsync(code), interval = "1d" }, Ct);

    private async Task<JsonElement> EstimateAsync(ApiSession session, string code) =>
        await session.GetJsonAsync<JsonElement>($"/api/providers/alpaca/backfill-estimate?instrumentId={await InstrumentIdAsync(code)}&interval=1d", Ct);

    private async Task ShouldBeAcceptedAsync(ApiSession session, string code)
    {
        using var response = await RequestAsync(session, code);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, code);
    }

    private static async Task ShouldBeRefusedAsync(HttpResponseMessage response, string reason)
    {
        using (response)
        {
            response.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
            var problem = await response.ReadProblemAsync(Ct);
            problem.Code().ShouldBe("rate_limited");
            problem.GetProperty("reason").GetString().ShouldBe(reason);
        }
    }

    private async Task<Guid> InstrumentIdAsync(string code) =>
        (Guid)(await ProviderHost.ScalarAsync(api.ConnectionString, "SELECT id FROM market.instruments WHERE code = $1", code))!;

    private async Task<int> SpentByAllUsersAsync() => (int)(long)(await ProviderHost.ScalarAsync(
        api.ConnectionString,
        "SELECT coalesce(sum(coalesce(used_requests, reserved_requests)), 0) FROM market.user_backfill_requests WHERE requested_at >= now() - interval '1 day'"))!;
}
