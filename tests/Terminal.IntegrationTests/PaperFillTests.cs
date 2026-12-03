using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.IntegrationTests.Infrastructure;
using Terminal.Modules.PaperTrading;
using Terminal.Modules.PaperTrading.Data;
using Terminal.Modules.PaperTrading.Fills;
using Terminal.Modules.PaperTrading.Jobs;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>Fills, cancels and expiry against real PostgreSQL.</summary>
public sealed class PaperFillTests(ApiFixture api)
{
    private const int RaceRounds = 100;
    private const int RaceUsers = 4;
    private readonly PaperKit kit = new(api);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset Now => TimeProvider.System.GetUtcNow();

    [Fact]
    public async Task Ten_at_250_partly_filled_four_at_249_90_then_canceled_matches_the_plan_to_the_kurus()
    {
        using var user = await kit.CreateUserAsync(Ct);
        var thyao = await kit.InstrumentAsync("BIST:THYAO", Ct);
        var order = await PaperKit.PlaceAcceptedAsync(user, PaperKit.Limit(thyao, "buy", 10, 250m), Ct);
        order.ReservedAmount.ShouldBe("2501");

        (await kit.FillAsync(PaperKit.Quote(thyao.Id, 249.80m, 249.90m, size: 4, Now), Ct)).ShouldBe(1);

        var partial = await kit.OrderAsync(order.Id);
        (partial.Status, partial.FilledQuantity, partial.ReservedAmount, partial.AvgFillPrice).ShouldBe((OrderStatuses.PartiallyFilled, 4m, 1500.60m, 249.90m));
        var balance = await kit.BalanceAsync(user.AccountId, "TRY");
        (balance.Balance, balance.Reserved).ShouldBe((999_000.01m, 1500.60m));
        (await kit.LedgerAsync(order.Id)).Select(l => (l.Kind, l.Amount)).ShouldBe(
            [
                (LedgerKinds.Reserve, 2501.00m),
                (LedgerKinds.Trade, -999.60m),
                (LedgerKinds.Commission, -0.39m),
                (LedgerKinds.Release, 0.41m),
            ],
            ignoreOrder: true);

        using var cancel = await PaperKit.CancelAsync(user, order.Id, Ct);
        cancel.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await kit.LedgerAsync(order.Id)).Select(l => (l.Kind, l.Amount, l.FillId)).ShouldContain((LedgerKinds.Release, 1500.60m, null));
        balance = await kit.BalanceAsync(user.AccountId, "TRY");
        (balance.Balance, balance.Reserved).ShouldBe((999_000.01m, 0m));
        var position = await kit.ReadAsync(db => db.Positions.AsNoTracking().SingleAsync(p => p.AccountId == user.AccountId, Ct));
        (position.Quantity, position.AvgCost).ShouldBe((4m, 249.90m));
        await kit.ShouldReconcileAsync(user.AccountId);
    }

    [Fact]
    public async Task A_quote_delivered_twice_changes_fills_ledger_and_position_once()
    {
        using var user = await kit.CreateUserAsync(Ct);
        var asels = await kit.InstrumentAsync("BIST:ASELS", Ct);
        var order = await PaperKit.PlaceAcceptedAsync(user, PaperKit.Limit(asels, "buy", 10, 100m), Ct);
        var quote = PaperKit.Quote(asels.Id, 99.40m, 99.50m, size: null, Now);

        (await kit.FillAsync(quote, Ct)).ShouldBe(1);
        var afterFirst = await kit.BalanceAsync(user.AccountId, "TRY");
        (await kit.FillAsync(quote, Ct)).ShouldBe(0);

        (await kit.ReadAsync(db => db.Fills.CountAsync(f => f.OrderId == order.Id, Ct))).ShouldBe(1);
        (await kit.LedgerAsync(order.Id)).Count(l => l.Kind == LedgerKinds.Trade).ShouldBe(1);
        (await kit.ReadAsync(db => db.Positions.AsNoTracking().SingleAsync(p => p.AccountId == user.AccountId, Ct))).Quantity.ShouldBe(10m);
        (await kit.BalanceAsync(user.AccountId, "TRY")).Balance.ShouldBe(afterFirst.Balance);
        (await kit.OrderAsync(order.Id)).Status.ShouldBe(OrderStatuses.Filled);
        await kit.ShouldReconcileAsync(user.AccountId);
    }

    [Fact]
    public async Task Fill_and_cancel_raced_a_hundred_times_always_leave_filled_plus_canceled_equal_to_quantity()
    {
        var users = new List<PaperUser>();
        for (var i = 0; i < RaceUsers; i++)
        {
            users.Add(await kit.CreateUserAsync(Ct));
        }

        var bimas = await kit.InstrumentAsync("BIST:BIMAS", Ct);
        for (var round = 0; round < RaceRounds; round++)
        {
            var user = users[round % RaceUsers];
            var order = await PaperKit.PlaceAcceptedAsync(user, PaperKit.Limit(bimas, "buy", 10, 100m), Ct);
            var quote = PaperKit.Quote(bimas.Id, 99.90m, 100m, size: 4, Now);
            using var barrier = new Barrier(2);
            var fill = Task.Run(async () => { barrier.SignalAndWait(Ct); return await kit.FillAsync(quote, Ct); }, Ct);
            var cancel = Task.Run(async () => { barrier.SignalAndWait(Ct); using var r = await PaperKit.CancelAsync(user, order.Id, Ct); return r.StatusCode; }, Ct);
            await Task.WhenAll(fill, cancel);

            (await cancel).ShouldBe(HttpStatusCode.OK);
            var final = await kit.OrderAsync(order.Id);
            final.Status.ShouldBe(OrderStatuses.Canceled);
            final.FilledQuantity.ShouldBeOneOf(0m, 4m);
            (final.FilledQuantity + final.Remaining).ShouldBe(final.Quantity);
            final.ReservedAmount.ShouldBe(0m);
            var ledger = await kit.LedgerAsync(order.Id);
            var spent = -ledger.Where(l => l.Kind is LedgerKinds.Trade or LedgerKinds.Commission).Sum(l => l.Amount);
            (spent + ledger.Where(l => l.Kind == LedgerKinds.Release).Sum(l => l.Amount)).ShouldBe(ledger.Single(l => l.Kind == LedgerKinds.Reserve).Amount);
        }

        foreach (var user in users)
        {
            (await kit.BalanceAsync(user.AccountId, "TRY")).Reserved.ShouldBe(0m);
            user.Dispose();
        }

        await kit.ShouldReconcileAsync([.. users.Select(u => u.AccountId)]);
    }

    [Fact]
    public async Task Stale_out_of_session_and_snapshot_quotes_never_fill_and_the_order_stays_open()
    {
        using var user = await kit.CreateUserAsync(Ct);
        var eregl = await kit.InstrumentAsync("BIST:EREGL", Ct);
        var order = await PaperKit.PlaceAcceptedAsync(user, PaperKit.Limit(eregl, "buy", 10, 100m), Ct);

        (await kit.FillAsync(PaperKit.Quote(eregl.Id, 98m, 99m, null, Now.AddSeconds(-6)), Ct)).ShouldBe(0);
        (await kit.FillAsync(PaperKit.Quote(eregl.Id, 98m, 99m, null, Now, Feeds.ApinoktamSnapshot), Ct)).ShouldBe(0);
        var saturday = NextSaturdayNoonUtc();
        var closedSessions = new MarketSessions(Options.Create(new SessionOptions { AlwaysOpen = false }));
        var weekendProcessor = new FillProcessor(kit.Services.GetRequiredService<IServiceScopeFactory>(), closedSessions, new FixedTime(saturday));
        (await weekendProcessor.ProcessAsync(PaperKit.Quote(eregl.Id, 98m, 99m, null, saturday), Ct)).ShouldBe(0);

        var open = await kit.OrderAsync(order.Id);
        (open.Status, open.FilledQuantity, open.ReservedAmount).ShouldBe((OrderStatuses.Open, 0m, 1000.40m));
        await kit.ShouldReconcileAsync(user.AccountId);
    }

    [Fact]
    public async Task A_market_buy_whose_price_runs_past_its_buffer_is_canceled_and_its_reserve_released()
    {
        using var user = await kit.CreateUserAsync(Ct);
        var pgsus = await kit.InstrumentAsync("BIST:PGSUS", Ct);
        await kit.WriteCachedQuoteAsync(pgsus.Id, Now, bid: 99.9m, ask: 100m);
        var order = await PaperKit.PlaceAcceptedAsync(user, new { instrumentId = pgsus.Id, side = "buy", type = "market", tif = "day", quantity = 10 }, Ct);
        order.ReservedAmount.ShouldBe("1050.42");

        (await kit.FillAsync(PaperKit.Quote(pgsus.Id, 105.90m, 106m, null, Now), Ct)).ShouldBe(0);
        // Once canceled it is no longer a candidate, so a later quote neither fills it nor records anything for it.
        var later = PaperKit.Quote(pgsus.Id, 99.90m, 100m, null, Now);
        (await kit.FillAsync(later, Ct)).ShouldBe(0);

        var canceled = await kit.OrderAsync(order.Id);
        (canceled.Status, canceled.RejectCode, canceled.FilledQuantity, canceled.ReservedAmount)
            .ShouldBe((OrderStatuses.Canceled, "price_beyond_buffer", 0m, 0m));
        (await kit.LedgerAsync(order.Id)).Select(l => (l.Kind, l.Amount)).ShouldBe(
            [(LedgerKinds.Reserve, 1050.42m), (LedgerKinds.Release, 1050.42m)],
            ignoreOrder: true);
        (await kit.BalanceAsync(user.AccountId, "TRY")).Reserved.ShouldBe(0m);
        var laterExecution = DeterministicId.From(order.Id, later.EventId);
        (await kit.ReadAsync(db => db.Inbox.CountAsync(i => i.EventId == laterExecution, Ct))).ShouldBe(0);
        await kit.ShouldReconcileAsync(user.AccountId);
    }

    [Fact]
    public async Task A_day_order_expires_at_its_session_end_once_even_with_two_expiry_runs_at_once()
    {
        using var user = await kit.CreateUserAsync(Ct);
        var kchol = await kit.InstrumentAsync("BIST:KCHOL", Ct);
        var day = await PaperKit.PlaceAcceptedAsync(user, PaperKit.Limit(kchol, "buy", 10, 100m), Ct);
        var gtc = await PaperKit.PlaceAcceptedAsync(user, PaperKit.Limit(kchol, "buy", 10, 100m, "gtc"), Ct);
        var calendar = MarketCalendar.For(Markets.Bist, alwaysOpen: true);
        day.ExpiresAt.ShouldBe(calendar.SessionEnd(calendar.SessionDate(day.CreatedAt)));
        gtc.ExpiresAt.ShouldBe(gtc.CreatedAt.AddDays(30));

        // The clock cannot be moved for the shared server, so the session end is moved into the past instead.
        var now = Now;
        await kit.ReadAsync(db => db.Orders.Where(o => o.Id == day.Id).ExecuteUpdateAsync(o => o.SetProperty(x => x.ExpiresAt, now.AddMinutes(-1)), Ct));
        using var barrier = new Barrier(2);
        await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            await using var scope = kit.Services.CreateAsyncScope();
            barrier.SignalAndWait(Ct);
            return await scope.ServiceProvider.GetRequiredService<OrderExpiry>().RunOnceAsync(now, Ct);
        }, Ct)));

        var expired = await kit.OrderAsync(day.Id);
        (expired.Status, expired.ReservedAmount).ShouldBe((OrderStatuses.Expired, 0m));
        (await kit.LedgerAsync(day.Id)).Count(l => l.Kind == LedgerKinds.Release).ShouldBe(1);
        (await kit.OrderAsync(gtc.Id)).Status.ShouldBe(OrderStatuses.Open);
        (await kit.BalanceAsync(user.AccountId, "TRY")).Reserved.ShouldBe(1000.40m);
        await kit.ShouldReconcileAsync(user.AccountId);
    }

    [Fact]
    public async Task Of_two_concurrent_sells_beyond_the_sellable_quantity_one_is_refused()
    {
        using var user = await kit.CreateUserAsync(Ct);
        var sise = await kit.InstrumentAsync("BIST:SISE", Ct);
        await PaperKit.PlaceAcceptedAsync(user, PaperKit.Limit(sise, "buy", 10, 100m), Ct);
        (await kit.FillAsync(PaperKit.Quote(sise.Id, 98.90m, 99m, null, Now), Ct)).ShouldBe(1);
        using var barrier = new Barrier(2);

        var answers = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            barrier.SignalAndWait(Ct);
            using var response = await PaperKit.PlaceAsync(user, Guid.NewGuid(), PaperKit.Limit(sise, "sell", 6, 200m), Ct);
            return (response.StatusCode, Code: response.IsSuccessStatusCode ? null : (await response.ReadProblemAsync(Ct)).Code());
        }, Ct)));

        answers.Count(a => a.StatusCode == HttpStatusCode.Created).ShouldBe(1);
        answers.ShouldContain((HttpStatusCode.UnprocessableEntity, "insufficient_position"));
        var position = await kit.ReadAsync(db => db.Positions.AsNoTracking().SingleAsync(p => p.AccountId == user.AccountId, Ct));
        (position.Quantity, position.ReservedQuantity).ShouldBe((10m, 6m));
        await kit.ShouldReconcileAsync(user.AccountId);
    }

    private static DateTimeOffset NextSaturdayNoonUtc()
    {
        var date = Now.UtcDateTime.Date;
        var days = ((int)DayOfWeek.Saturday - (int)date.DayOfWeek + 7) % 7;
        return new DateTimeOffset(date.AddDays(days == 0 ? 7 : days).AddHours(12), TimeSpan.Zero);
    }
}
