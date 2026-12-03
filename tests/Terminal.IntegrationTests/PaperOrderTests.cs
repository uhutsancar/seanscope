using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Terminal.IntegrationTests.Infrastructure;
using Terminal.Modules.PaperTrading;
using Terminal.Modules.PaperTrading.Data;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>Order intake, idempotency and buying power, against real PostgreSQL.</summary>
public sealed class PaperOrderTests(ApiFixture api)
{
    private const string Garan = "BIST:GARAN";
    private const string Akbnk = "BIST:AKBNK";
    private readonly PaperKit kit = new(api);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Twenty_concurrent_requests_with_one_key_create_one_order_one_reserve_and_one_ledger_line()
    {
        using var user = await kit.CreateUserAsync(Ct);
        var garan = await kit.InstrumentAsync(Garan, Ct);
        var key = Guid.NewGuid();
        var body = PaperKit.Limit(garan, "buy", 10, 100m);
        using var barrier = new Barrier(20);

        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(async () =>
        {
            barrier.SignalAndWait(Ct);
            using var response = await PaperKit.PlaceAsync(user, key, body, Ct);
            return (response.StatusCode, Order: await response.Content.ReadFromJsonAsync<OrderResponse>(Ct));
        }, Ct)));

        responses.ShouldAllBe(r => r.StatusCode == HttpStatusCode.Created);
        var orderId = responses[0].Order!.Id;
        responses.ShouldAllBe(r => r.Order!.Id == orderId);
        var orders = await kit.ReadAsync(db => db.Orders.CountAsync(o => o.AccountId == user.AccountId, Ct));
        orders.ShouldBe(1);
        (await kit.LedgerAsync(orderId)).ShouldHaveSingleItem().Kind.ShouldBe(LedgerKinds.Reserve);
        (await kit.BalanceAsync(user.AccountId, "TRY")).Reserved.ShouldBe(1000.40m);
        await kit.ShouldReconcileAsync(user.AccountId);
    }

    [Fact]
    public async Task The_same_key_with_another_payload_is_refused_with_idempotency_key_reused()
    {
        using var user = await kit.CreateUserAsync(Ct);
        var garan = await kit.InstrumentAsync(Garan, Ct);
        var key = Guid.NewGuid();
        using (var first = await PaperKit.PlaceAsync(user, key, PaperKit.Limit(garan, "buy", 10, 100m), Ct))
        {
            first.StatusCode.ShouldBe(HttpStatusCode.Created);
        }

        using var second = await PaperKit.PlaceAsync(user, key, PaperKit.Limit(garan, "buy", 11, 100m), Ct);

        second.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await second.ReadProblemAsync(Ct)).Code().ShouldBe("idempotency_key_reused");
    }

    [Fact]
    public async Task Of_two_concurrent_buys_worth_sixty_percent_each_exactly_one_is_accepted()
    {
        using var user = await kit.CreateUserAsync(Ct);
        var garan = await kit.InstrumentAsync(Garan, Ct);
        using var barrier = new Barrier(2);

        var statuses = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            barrier.SignalAndWait(Ct);
            using var response = await PaperKit.PlaceAsync(user, Guid.NewGuid(), PaperKit.Limit(garan, "buy", 6000, 100m), Ct);
            return (response.StatusCode, Code: response.IsSuccessStatusCode ? null : (await response.ReadProblemAsync(Ct)).Code());
        }, Ct)));

        statuses.Count(s => s.StatusCode == HttpStatusCode.Created).ShouldBe(1);
        statuses.ShouldContain((HttpStatusCode.UnprocessableEntity, "insufficient_buying_power"));
        var balance = await kit.BalanceAsync(user.AccountId, "TRY");
        balance.Reserved.ShouldBe(600_240m);
        (balance.Balance - balance.Reserved).ShouldBeGreaterThanOrEqualTo(0m);
        await kit.ShouldReconcileAsync(user.AccountId);
    }

    [Fact]
    public async Task A_committed_order_whose_response_was_lost_is_returned_again_for_the_same_key()
    {
        using var user = await kit.CreateUserAsync(Ct);
        var garan = await kit.InstrumentAsync(Garan, Ct);
        var key = Guid.NewGuid();
        var body = PaperKit.Limit(garan, "buy", 5, 100m);

        await Should.ThrowAsync<Exception>(() => PaperKit.PlaceAsync(user, key, body, Ct, dropResponse: true));
        var committed = await kit.ReadAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.AccountId == user.AccountId, Ct));

        using var retry = await PaperKit.PlaceAsync(user, key, body, Ct);
        retry.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await retry.Content.ReadFromJsonAsync<OrderResponse>(Ct))!.Id.ShouldBe(committed.Id);
        (await kit.ReadAsync(db => db.Orders.CountAsync(o => o.AccountId == user.AccountId, Ct))).ShouldBe(1);
    }

    [Fact]
    public async Task Refusals_are_kept_as_rejected_orders_and_replayed_for_the_same_key()
    {
        using var user = await kit.CreateUserAsync(Ct);
        var garan = await kit.InstrumentAsync(Garan, Ct);
        var key = Guid.NewGuid();
        var offTick = PaperKit.Limit(garan, "buy", 10, 250.10m);

        using var first = await PaperKit.PlaceAsync(user, key, offTick, Ct);
        using var again = await PaperKit.PlaceAsync(user, key, offTick, Ct);

        first.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var problem = await first.ReadProblemAsync(Ct);
        problem.Code().ShouldBe("invalid_tick_size");
        var orderId = problem.GetProperty("orderId").GetGuid();
        again.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await again.ReadProblemAsync(Ct)).GetProperty("orderId").GetGuid().ShouldBe(orderId);
        var history = await user.Session.GetJsonAsync<List<OrderResponse>>($"{PaperKit.OrdersPath}?status=closed", Ct);
        history.ShouldHaveSingleItem().Status.ShouldBe(OrderStatuses.Rejected);
        (await kit.BalanceAsync(user.AccountId, "TRY")).Reserved.ShouldBe(0m);
    }

    [Fact]
    public async Task A_market_order_needs_a_fresh_quote_and_reserves_a_five_percent_buffer()
    {
        using var user = await kit.CreateUserAsync(Ct);
        var akbnk = await kit.InstrumentAsync(Akbnk, Ct);
        var market = new { instrumentId = akbnk.Id, side = "buy", type = "market", tif = "day", quantity = 10 };

        await kit.WriteCachedQuoteAsync(akbnk.Id, asOf: TimeProvider.System.GetUtcNow().AddSeconds(-30));
        using (var stale = await PaperKit.PlaceAsync(user, Guid.NewGuid(), market, Ct))
        {
            (await stale.ReadProblemAsync(Ct)).Code().ShouldBe("no_fresh_quote");
        }

        await kit.WriteCachedQuoteAsync(akbnk.Id, asOf: TimeProvider.System.GetUtcNow());
        var order = await PaperKit.PlaceAcceptedAsync(user, market, Ct);

        order.ReservedAmount.ShouldBe("1050.42");
        await kit.ShouldReconcileAsync(user.AccountId);
    }

    [Fact]
    public async Task Orders_sharing_a_timestamp_are_neither_skipped_nor_repeated_across_pages()
    {
        using var user = await kit.CreateUserAsync(Ct);
        var garan = await kit.InstrumentAsync(Garan, Ct);
        for (var i = 0; i < 3; i++)
        {
            await PaperKit.PlaceAcceptedAsync(user, PaperKit.Limit(garan, "buy", 1, 100m), Ct);
        }

        var shared = new DateTimeOffset(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);
        await kit.ReadAsync(db => db.Orders.Where(o => o.AccountId == user.AccountId).ExecuteUpdateAsync(o => o.SetProperty(x => x.CreatedAt, shared), Ct));

        var first = await user.Session.GetJsonAsync<List<OrderResponse>>($"{PaperKit.OrdersPath}?limit=2", Ct);
        var last = first[^1];
        var cursor = Uri.EscapeDataString(last.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
        var second = await user.Session.GetJsonAsync<List<OrderResponse>>($"{PaperKit.OrdersPath}?limit=2&before={cursor}&beforeId={last.Id}", Ct);

        first.Count.ShouldBe(2);
        second.ShouldHaveSingleItem();
        first.Concat(second).Select(o => o.Id).Distinct().Count().ShouldBe(3);
    }

    [Fact]
    public async Task A_request_without_an_idempotency_key_is_refused()
    {
        using var user = await kit.CreateUserAsync(Ct);
        var garan = await kit.InstrumentAsync(Garan, Ct);

        using var response = await user.Session.PostAsync(PaperKit.OrdersPath, PaperKit.Limit(garan, "buy", 1, 100m), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.ReadProblemAsync(Ct)).Code().ShouldBe("idempotency_key_missing");
    }

    [Fact]
    public async Task Another_users_order_reads_and_cancels_as_not_found()
    {
        using var owner = await kit.CreateUserAsync(Ct);
        using var other = await kit.CreateUserAsync(Ct);
        var garan = await kit.InstrumentAsync(Garan, Ct);
        var order = await PaperKit.PlaceAcceptedAsync(owner, PaperKit.Limit(garan, "buy", 1, 100m), Ct);

        using var read = await other.Session.GetAsync($"{PaperKit.OrdersPath}/{order.Id}", Ct);
        using var cancel = await PaperKit.CancelAsync(other, order.Id, Ct);

        read.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        cancel.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await kit.OrderAsync(order.Id)).Status.ShouldBe(OrderStatuses.Open);
        (await other.Session.GetJsonAsync<List<OrderResponse>>(PaperKit.OrdersPath, Ct)).ShouldBeEmpty();
    }
}
