using Microsoft.EntityFrameworkCore;
using Shouldly;
using Terminal.IntegrationTests.Infrastructure;
using Terminal.Modules.PaperTrading.Jobs;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>Every other paper test ends clean; deliberately broken data is reported with its ids.</summary>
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

    [Fact]
    public async Task A_scheduled_pass_checks_only_accounts_changed_since_the_last_one_and_is_skipped_inside_the_gap()
    {
        var (active, quiet) = await ActiveAndQuietAccountsWithBrokenBalancesAsync();
        using var activeUser = active;
        using var quietUser = quiet;
        var gap = TimeSpan.FromHours(1);
        var now = DateTimeOffset.UtcNow;

        // The first pass a database ever runs checks every account.
        var first = (await kit.RunScheduledReconciliationAsync(now, TimeSpan.Zero)).ShouldNotBeNull();
        first.ShouldContain(m => m.AccountId == active.AccountId && m.Check == Reconciler.BalanceCheck);
        first.ShouldContain(m => m.AccountId == quiet.AccountId && m.Check == Reconciler.BalanceCheck);
        (await kit.RunScheduledReconciliationAsync(now.AddMinutes(1), gap)).ShouldBeNull("another pass ran less than the gap ago");

        var next = (await kit.RunScheduledReconciliationAsync(now + gap, gap)).ShouldNotBeNull();
        next.ShouldContain(m => m.AccountId == active.AccountId);
        next.ShouldNotContain(m => m.AccountId == quiet.AccountId, "an account without activity since the last pass is not read again");
        (await kit.ReconcileAsync(quiet.AccountId)).ShouldHaveSingleItem().Check.ShouldBe(Reconciler.BalanceCheck);
    }

    [Fact]
    public async Task A_weekly_scheduled_pass_reads_every_account_again_and_finds_damage_on_a_quiet_one()
    {
        var (active, quiet) = await ActiveAndQuietAccountsWithBrokenBalancesAsync();
        using var activeUser = active;
        using var quietUser = quiet;
        var gap = TimeSpan.FromHours(1);
        var now = DateTimeOffset.UtcNow;
        (await kit.RunScheduledReconciliationAsync(now, TimeSpan.Zero)).ShouldNotBeNull();

        // Passes inside the week follow the changes, so the quiet account's damage stays out of them.
        foreach (var inside in new[] { now + gap, now + Reconciler.FullPassInterval - gap })
        {
            (await kit.RunScheduledReconciliationAsync(inside, gap)).ShouldNotBeNull()
                .ShouldNotContain(m => m.AccountId == quiet.AccountId);
        }

        var weekly = (await kit.RunScheduledReconciliationAsync(now + Reconciler.FullPassInterval, gap)).ShouldNotBeNull();
        weekly.ShouldContain(m => m.AccountId == quiet.AccountId && m.Check == Reconciler.BalanceCheck);
        weekly.ShouldContain(m => m.AccountId == active.AccountId && m.Check == Reconciler.BalanceCheck);

        (await kit.RunScheduledReconciliationAsync(now + Reconciler.FullPassInterval + gap, gap)).ShouldNotBeNull()
            .ShouldNotContain(m => m.AccountId == quiet.AccountId, "the next full pass is a week away again");
    }

    /// <summary>
    /// Two accounts whose cash balance was moved by hand without a ledger entry: one also has a fresh order, the
    /// other's whole history is long past, as if it had not traded for years. Scheduled passes start from scratch.
    /// </summary>
    private async Task<(PaperUser Active, PaperUser Quiet)> ActiveAndQuietAccountsWithBrokenBalancesAsync()
    {
        var active = await kit.CreateUserAsync(Ct);
        var quiet = await kit.CreateUserAsync(Ct);
        var sahol = await kit.InstrumentAsync("BIST:SAHOL", Ct);
        await PaperKit.PlaceAcceptedAsync(active, PaperKit.Limit(sahol, "buy", 1, 90m), Ct);
        foreach (var account in new[] { active.AccountId, quiet.AccountId })
        {
            await kit.ReadAsync(db => db.CashBalances.Where(b => b.AccountId == account && b.Currency == "TRY")
                .ExecuteUpdateAsync(b => b.SetProperty(x => x.Balance, x => x.Balance + 1), Ct));
        }

        var past = new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);
        await kit.ReadAsync(db => db.Ledger.Where(l => l.AccountId == quiet.AccountId).ExecuteUpdateAsync(l => l.SetProperty(x => x.CreatedAt, past), Ct));
        await kit.ResetScheduledReconciliationAsync();
        return (active, quiet);
    }
}
