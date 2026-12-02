using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Terminal.Contracts.Identity;
using Terminal.Modules.PaperTrading.Data;
using Terminal.Modules.PaperTrading.Orders;

namespace Terminal.Modules.PaperTrading.Accounts;

/// <summary>plan-04 §8: every read goes to the primary PostgreSQL; nothing is served from a replica or a cache.</summary>
internal static class AccountEndpoints
{
    private const int MaxPositions = 500;

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var paper = endpoints.MapGroup("/api/paper").RequireAuthorization();
        paper.MapGet("/account", GetAccountAsync);
        paper.MapGet("/balances", GetBalancesAsync);
        paper.MapGet("/positions", GetPositionsAsync);
        paper.MapGet("/fills", GetFillsAsync);
    }

    private static async Task<IResult> GetAccountAsync(
        ClaimsPrincipal user,
        AccountOpener accounts,
        PaperDb db,
        IOptions<PaperOptions> options,
        CancellationToken cancellationToken)
    {
        var accountId = await accounts.EnsureAsync(user.GetUserId(), cancellationToken);
        var createdAt = await db.Accounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => a.CreatedAt).SingleAsync(cancellationToken);
        var rates = options.Value.CommissionRates.ToDictionary(pair => pair.Key, pair => Amount.Text(pair.Value), StringComparer.Ordinal);
        return TypedResults.Ok(new AccountResponse(accountId, createdAt, rates));
    }

    private static async Task<IResult> GetBalancesAsync(ClaimsPrincipal user, AccountOpener accounts, PaperDb db, CancellationToken cancellationToken)
    {
        var accountId = await accounts.EnsureAsync(user.GetUserId(), cancellationToken);
        var rows = await db.CashBalances.AsNoTracking()
            .Where(b => b.AccountId == accountId)
            .OrderBy(b => b.Currency)
            .Select(b => new { b.Currency, b.Balance, b.Reserved })
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(rows.Select(b => new BalanceResponse(
            b.Currency,
            Amount.Text(b.Balance),
            Amount.Text(b.Reserved),
            Amount.Text(b.Balance - b.Reserved))).ToList());
    }

    private static async Task<IResult> GetPositionsAsync(ClaimsPrincipal user, AccountOpener accounts, PaperDb db, CancellationToken cancellationToken)
    {
        var accountId = await accounts.EnsureAsync(user.GetUserId(), cancellationToken);
        var rows = await db.Positions.AsNoTracking()
            .Where(p => p.AccountId == accountId && (p.Quantity > 0 || p.ReservedQuantity > 0))
            .OrderBy(p => p.InstrumentId)
            .Take(MaxPositions)
            .Select(p => new { p.InstrumentId, p.Quantity, p.ReservedQuantity, p.AvgCost, p.Currency })
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(rows.Select(p => new PositionResponse(
            p.InstrumentId,
            Amount.Text(p.Quantity),
            Amount.Text(p.ReservedQuantity),
            Amount.Text(p.Quantity - p.ReservedQuantity),
            Amount.Text(p.AvgCost),
            p.Currency)).ToList());
    }

    private static async Task<IResult> GetFillsAsync(
        DateTimeOffset? before,
        int? limit,
        ClaimsPrincipal user,
        AccountOpener accounts,
        PaperDb db,
        CancellationToken cancellationToken)
    {
        var take = limit ?? OrderEndpoints.DefaultLimit;
        if (take is < 1 or > OrderEndpoints.MaxLimit)
        {
            return Problems.Invalid("limit", $"limit 1 ile {OrderEndpoints.MaxLimit} arasında olmalı.");
        }

        var accountId = await accounts.EnsureAsync(user.GetUserId(), cancellationToken);
        var query = db.Fills.AsNoTracking().Where(f => f.AccountId == accountId);
        if (before is { } cursor)
        {
            query = query.Where(f => f.OccurredAt < cursor);
        }

        var rows = await query.OrderByDescending(f => f.OccurredAt).ThenByDescending(f => f.Id).Take(take).ToListAsync(cancellationToken);
        return TypedResults.Ok(rows.Select(f => new FillResponse(
            f.Id,
            f.OrderId,
            f.InstrumentId,
            f.Side,
            Amount.Text(f.Quantity),
            Amount.Text(f.Price),
            Amount.Text(f.Commission),
            f.OccurredAt)).ToList());
    }
}
