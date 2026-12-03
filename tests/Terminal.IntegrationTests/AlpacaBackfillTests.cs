extern alias worker;

using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Terminal.Contracts.Market;
using Terminal.IntegrationTests.Infrastructure;
using worker::Terminal.MarketWorker.Providers.Alpaca;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>One right per page, the page caps, coverage, a user's spending, and feed=iex on every request.</summary>
public sealed class AlpacaBackfillTests(ApiFixture api) : IAsyncLifetime
{
    private static readonly DateTimeOffset To = new(2026, 11, 25, 16, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset From = To.AddHours(-2);
    private FakeProviderServer server = null!;

    public async ValueTask InitializeAsync()
    {
        server = await FakeProviderServer.StartAsync();
        server.AlpacaBars = ServePagesAsync;
    }

    public async ValueTask DisposeAsync() => await server.DisposeAsync();

    [Fact]
    public async Task Three_pages_cost_three_rights_and_the_covered_range_is_never_asked_again()
    {
        var scope = await NewScopeAsync();
        using var host = ProviderHost.Build(api, server, scope);
        var backfill = host.Services.GetRequiredService<AlpacaBackfill>();
        var request = new BackfillRequest(["MSFT", "AAPL"], BarIntervals.OneMinute, From, To);

        var outcome = await backfill.RunAsync(request, null, null, TestContext.Current.CancellationToken);

        outcome.Status.ShouldBe(BackfillStatuses.Completed);
        outcome.Pages.ShouldBe(3);
        server.RestRequests("/v2/stocks/bars").ShouldBe(3);
        (await ProviderHost.UsedAsync(api.ConnectionString, "alpaca", scope)).ShouldBe(3);
        (await CountAsync("SELECT count(*) FROM market.bars b JOIN market.instruments i ON i.id = b.instrument_id WHERE i.code = 'US:AAPL' AND b.feed = 'alpaca-iex' AND b.interval = '1m' AND b.source = 'provider' AND b.bucket_start >= $1", From)).ShouldBe(3);
        (await CountAsync("SELECT count(*) FROM market.bars b JOIN market.instruments i ON i.id = b.instrument_id WHERE i.code = 'US:AAPL' AND b.feed = 'alpaca-iex' AND b.interval = '5m' AND b.bucket_start >= $1", From)).ShouldBeGreaterThan(0);

        var again = await backfill.RunAsync(request, null, null, TestContext.Current.CancellationToken);

        again.Status.ShouldBe(BackfillStatuses.Skipped);
        server.RestRequests("/v2/stocks/bars").ShouldBe(3);
        (await ProviderHost.UsedAsync(api.ConnectionString, "alpaca", scope)).ShouldBe(3);
    }

    [Fact]
    public async Task The_page_cap_stops_the_run_and_marks_the_history_partially_loaded()
    {
        var scope = await NewScopeAsync();
        using var host = ProviderHost.Build(api, server, scope, settings: new Dictionary<string, string?> { ["Alpaca:MaxPagesPerBackfill"] = "2" });
        var request = new BackfillRequest(["NVDA", "TSLA"], BarIntervals.OneMinute, From, To);

        var outcome = await host.Services.GetRequiredService<AlpacaBackfill>().RunAsync(request, null, null, TestContext.Current.CancellationToken);

        outcome.Status.ShouldBe(BackfillStatuses.Partial);
        server.RestRequests("/v2/stocks/bars").ShouldBe(2);
        (await ProviderHost.UsedAsync(api.ConnectionString, "alpaca", scope)).ShouldBe(2);
        (await ProviderHost.ScalarAsync(api.ConnectionString, "SELECT status FROM market.backfill_runs WHERE symbols = 'NVDA,TSLA' ORDER BY started_at DESC LIMIT 1")).ShouldBe("partial");
        // NVDA was finished before the run moved on to TSLA; TSLA is covered only up to its last loaded bar.
        (await CoveredToAsync("US:NVDA")).ShouldBe(To);
        (await CoveredToAsync("US:TSLA")).ShouldBe(From.AddMinutes(1));
    }

    [Fact]
    public async Task A_users_run_stops_at_the_cap_its_quota_counted_and_records_what_it_really_spent()
    {
        var scope = await NewScopeAsync();
        using var host = ProviderHost.Build(api, server, scope);
        var backfill = host.Services.GetRequiredService<AlpacaBackfill>();
        var commandId = Guid.NewGuid();
        await ProviderHost.ScalarAsync(
            api.ConnectionString,
            "INSERT INTO market.user_backfill_requests (command_id, user_id, requested_at, reserved_requests) VALUES ($1, $2, now(), 2)",
            commandId,
            Guid.NewGuid());

        // The worker's own limit is five pages; the command's cap of two is what the user's quota counted.
        var outcome = await backfill.RunAsync(new BackfillRequest(["GOOGL", "META"], BarIntervals.OneMinute, From, To, MaxPages: 2), null, commandId, TestContext.Current.CancellationToken);

        outcome.Status.ShouldBe(BackfillStatuses.Partial);
        outcome.Pages.ShouldBe(2);
        server.RestRequests("/v2/stocks/bars").ShouldBe(2);
        (await UsedRequestsAsync(commandId)).ShouldBe(2);

        // The same command delivered again (after a rebalance) finds GOOGL loaded: it asks for nothing and adds nothing.
        var again = await backfill.RunAsync(new BackfillRequest(["GOOGL"], BarIntervals.OneMinute, From, To, MaxPages: 2), null, commandId, TestContext.Current.CancellationToken);

        again.Status.ShouldBe(BackfillStatuses.Skipped);
        (await UsedRequestsAsync(commandId)).ShouldBe(2);
    }

    [Fact]
    public async Task Every_request_asks_for_the_iex_feed()
    {
        var scope = await NewScopeAsync();
        using var host = ProviderHost.Build(api, server, scope);
        await host.Services.GetRequiredService<AlpacaBackfill>().RunAsync(
            new BackfillRequest(["AMD"], BarIntervals.OneDay, To.AddDays(-30), To), null, null, TestContext.Current.CancellationToken);

        var requests = server.Requests.Where(r => r.Path == "/v2/stocks/bars").ToList();
        requests.ShouldNotBeEmpty();
        requests.ShouldAllBe(r => r.Query.Contains("feed=iex") && r.Query.Contains("adjustment=raw") && r.Query.Contains("limit=10000"));
    }

    /// <summary>
    /// Three pages ordered by symbol then time, as Alpaca returns multi-symbol bars: the first symbol on pages one and
    /// two, the second on pages two and three. A request without feed=iex is refused, so the test cannot pass by luck.
    /// </summary>
    private static async Task ServePagesAsync(HttpContext context)
    {
        var query = context.Request.Query;
        if (query["feed"] != "iex")
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var symbols = query["symbols"].ToString().Split(',');
        var token = query["page_token"].ToString();
        var bars = token switch
        {
            "" => new Dictionary<string, int[]> { [symbols[0]] = [0, 1] },
            "p2" => new Dictionary<string, int[]> { [symbols[0]] = [2], [symbols[^1]] = [0] },
            _ => new Dictionary<string, int[]> { [symbols[^1]] = [1] },
        };
        var next = token switch { "" => "p2", "p2" => "p3", _ => null };
        var start = DateTimeOffset.Parse(query["start"]!, CultureInfo.InvariantCulture);
        var page = new
        {
            bars = bars.ToDictionary(pair => pair.Key, pair => pair.Value.Select(minute => new
            {
                t = start.AddMinutes(minute).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                o = 10.5m, h = 11m, l = 10m, c = 10.75m, v = 300m, n = 4,
            })),
            next_page_token = next,
        };
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(JsonSerializer.Serialize(page));
    }

    private async Task<string> NewScopeAsync()
    {
        var scope = ProviderHost.NewScope();
        await ProviderHost.SetBudgetAsync(api.ConnectionString, "alpaca", scope, 500, 0);
        return scope;
    }

    private async Task<int?> UsedRequestsAsync(Guid commandId) =>
        (int?)await ProviderHost.ScalarAsync(api.ConnectionString, "SELECT used_requests FROM market.user_backfill_requests WHERE command_id = $1", commandId);

    private async Task<long> CountAsync(string sql, DateTimeOffset from) => (long)(await ProviderHost.ScalarAsync(api.ConnectionString, sql, from))!;

    private async Task<DateTimeOffset> CoveredToAsync(string code) =>
        new((DateTime)(await ProviderHost.ScalarAsync(api.ConnectionString,
            "SELECT max(c.covered_to) FROM market.bar_coverage c JOIN market.instruments i ON i.id = c.instrument_id WHERE i.code = $1", code))!, TimeSpan.Zero);
}
