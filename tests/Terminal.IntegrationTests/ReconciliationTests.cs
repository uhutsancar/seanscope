using Microsoft.EntityFrameworkCore;
using Shouldly;
using Terminal.IntegrationTests.Infrastructure;
using Terminal.Modules.PaperTrading.Jobs;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>plan-04 acceptance 14: every other paper test ends clean; deliberately broken data is reported with its ids.</summary>
public sealed class ReconciliationTests(ApiFixture api)
{
    private readonly PaperKit kit = new(api);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Corrupted_balances_and_positions_are_reported_with_their_ids_and_left_untouched()
    {
        using var user = await kit.CreateUserAsync(Ct);
        var sahol = await kit.InstrumentAsync("BIST:SAHOL", Ct);
        var bought = await PaperKit.PlaceAcceptedAsync(user, PaperKit.Limit(sahol, "buy", 10, 100m), Ct);
        (await kit.FillAsync(PaperKit.Quote(sahol.Id, 99.90m, 100m, size: null, TimeProvider.System.GetUtcNow()), Ct)).ShouldBe(1);
        var open = await PaperKit.PlaceAcceptedAsync(user, PaperKit.Limit(sahol, "buy", 5, 90m), Ct);
        await kit.ShouldReconcileAsync(user.AccountId);

        var account = user.AccountId;
        await kit.ReadAsync(db => db.CashBalances.Where(b => b.AccountId == account && b.Currency == "TRY")
            .ExecuteUpdateAsync(b => b.SetProperty(x => x.Balance, x => x.Balance + 1).SetProperty(x => x.Reserved, x => x.Reserved + 2), Ct));
        await kit.ReadAsync(db => db.Positions.Where(p => p.AccountId == account)
            .ExecuteUpdateAsync(p => p.SetProperty(x => x.Quantity, x => x.Quantity + 3), Ct));

        var mismatches = await kit.ReconcileAsync(account);

        mismatches.Select(m => m.Check).ShouldBe([Reconciler.BalanceCheck, Reconciler.ReservedCheck, Reconciler.PositionCheck], ignoreOrder: true);
        var balance = mismatches.Single(m => m.Check == Reconciler.BalanceCheck);
        (balance.Expected, balance.Actual).ShouldBe((1_000_000m - 1000.40m, 1_000_000m - 1000.40m + 1));
        var ledgerIds = await kit.ReadAsync(db => db.Ledger.Where(l => l.AccountId == account && l.Currency == "TRY").Select(l => l.Id).ToListAsync(Ct));
        balance.RelatedIds.ShouldBe(ledgerIds, ignoreOrder: true);
        mismatches.Single(m => m.Check == Reconciler.ReservedCheck).RelatedIds.ShouldBe([open.Id]);
        var fillIds = await kit.ReadAsync(db => db.Fills.Where(f => f.OrderId == bought.Id).Select(f => f.Id).ToListAsync(Ct));
        mismatches.Single(m => m.Check == Reconciler.PositionCheck).RelatedIds.ShouldBe(fillIds);
        (await kit.BalanceAsync(account, "TRY")).Balance.ShouldBe(1_000_000m - 1000.40m + 1, "reconciliation must not repair anything");
        (await kit.ReconcileAsync(account)).Count.ShouldBe(3);
    }
}
