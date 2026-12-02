using Microsoft.EntityFrameworkCore;
using Terminal.Contracts.Identity;
using Terminal.Modules.PaperTrading.Data;

namespace Terminal.Modules.PaperTrading.Accounts;

/// <summary>
/// plan-04 §2: one paper account per user, opened on registration and, as a fallback, on the first /api/paper call.
/// Opening is idempotent: concurrent first calls create one account and one set of initial deposits.
/// </summary>
internal sealed class AccountOpener(PaperDb db, TimeProvider time) : IUserRegisteredHandler
{
    /// <summary>plan-00 §8 starting balances; no currency conversion in v1.</summary>
    public static readonly IReadOnlyDictionary<string, decimal> InitialBalances = new Dictionary<string, decimal>(StringComparer.Ordinal)
    {
        ["TRY"] = 1_000_000m,
        ["USD"] = 50_000m,
    };

    public async Task HandleAsync(UserRegistered registered, CancellationToken cancellationToken) =>
        await EnsureAsync(registered.UserId, cancellationToken);

    public async Task<Guid> EnsureAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (await FindAsync(userId, cancellationToken) is { } existing)
        {
            return existing;
        }

        var now = time.GetUtcNow();
        var accountId = Guid.CreateVersion7(now);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var inserted = await db.Database.ExecuteSqlAsync(
            $"INSERT INTO paper.paper_accounts (id, user_id, created_at) VALUES ({accountId}, {userId}, {now}) ON CONFLICT (user_id) DO NOTHING",
            cancellationToken);
        if (inserted == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return await FindAsync(userId, cancellationToken) ?? throw new InvalidOperationException("The concurrent account insert vanished.");
        }

        foreach (var (currency, amount) in InitialBalances)
        {
            db.CashBalances.Add(new CashBalance { AccountId = accountId, Currency = currency, Balance = amount });
            db.Ledger.Add(new LedgerEntry
            {
                Id = Guid.CreateVersion7(now),
                AccountId = accountId,
                Currency = currency,
                Amount = amount,
                Kind = LedgerKinds.InitialDeposit,
                CreatedAt = now,
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return accountId;
    }

    private Task<Guid?> FindAsync(Guid userId, CancellationToken cancellationToken) =>
        db.Accounts.AsNoTracking().Where(a => a.UserId == userId).Select(a => (Guid?)a.Id).SingleOrDefaultAsync(cancellationToken);
}
