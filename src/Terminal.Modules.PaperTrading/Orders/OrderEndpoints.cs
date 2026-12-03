using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Terminal.Contracts.Identity;
using Terminal.Contracts.Market;
using Terminal.Modules.PaperTrading.Accounts;
using Terminal.Modules.PaperTrading.Data;

namespace Terminal.Modules.PaperTrading.Orders;

internal static class OrderEndpoints
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;
    private const string OpenFilter = "open";
    private const string ClosedFilter = "closed";
    private static readonly string[] Statuses =
    [
        OrderStatuses.Open, OrderStatuses.PartiallyFilled, OrderStatuses.Filled,
        OrderStatuses.Canceled, OrderStatuses.Expired, OrderStatuses.Rejected,
    ];

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var orders = endpoints.MapGroup("/api/paper/orders").RequireAuthorization();
        orders.MapPost("/", PlaceAsync).RequireRateLimiting(PaperTradingModule.OrderRateLimitPolicy);
        orders.MapPost("/{id:guid}/cancel", CancelAsync);
        orders.MapGet("/", ListAsync);
        orders.MapGet("/{id:guid}", GetAsync);
    }

    private static async Task<IResult> PlaceAsync(
        PlaceOrderRequest request,
        HttpRequest http,
        ClaimsPrincipal user,
        AccountOpener accounts,
        IInstrumentCatalog catalog,
        OrderPlacement placement,
        PaperMetrics metrics,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var started = time.GetTimestamp();
        var result = await PlaceCoreAsync(request, http, user, accounts, catalog, placement, cancellationToken);
        metrics.RecordOrderAccept(time.GetElapsedTime(started));
        return result;
    }

    private static async Task<IResult> PlaceCoreAsync(
        PlaceOrderRequest request,
        HttpRequest http,
        ClaimsPrincipal user,
        AccountOpener accounts,
        IInstrumentCatalog catalog,
        OrderPlacement placement,
        CancellationToken cancellationToken)
    {
        if (!Idempotency.TryRead(http, out var key) || key is not { } requestKey)
        {
            return Problems.KeyMissing();
        }

        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (OrderRequestRules.Normalize(request, errors) is not { } order)
        {
            return Problems.Invalid(errors);
        }

        var instrument = (await catalog.FindByIdsAsync([order.InstrumentId], cancellationToken)).SingleOrDefault();
        if (instrument is null)
        {
            return Problems.Invalid("instrumentId", "Bilinmeyen enstrüman.");
        }

        var accountId = await accounts.EnsureAsync(user.GetUserId(), cancellationToken);
        return await placement.PlaceAsync(accountId, requestKey, order, instrument, cancellationToken);
    }

    private static async Task<IResult> CancelAsync(
        Guid id,
        HttpRequest http,
        ClaimsPrincipal user,
        AccountOpener accounts,
        OrderTermination termination,
        CancellationToken cancellationToken)
    {
        if (!Idempotency.TryRead(http, out var key))
        {
            return Problems.KeyMissing();
        }

        var accountId = await accounts.EnsureAsync(user.GetUserId(), cancellationToken);
        var order = await termination.FindAsync(accountId, id, cancellationToken);
        return order is null ? Problems.NotFound() : await termination.CancelAsync(order, key, cancellationToken);
    }

    /// <summary>
    /// Newest first. The next page is before=createdAt&amp;beforeId=id of the last row: orders sharing a timestamp are
    /// ordered by id, so none is skipped or repeated at a page boundary. before alone still pages by time only.
    /// </summary>
    private static async Task<IResult> ListAsync(
        string? status,
        DateTimeOffset? before,
        Guid? beforeId,
        int? limit,
        ClaimsPrincipal user,
        AccountOpener accounts,
        PaperDb db,
        CancellationToken cancellationToken)
    {
        var take = limit ?? DefaultLimit;
        if (take is < 1 or > MaxLimit)
        {
            return Problems.Invalid("limit", $"limit 1 ile {MaxLimit} arasında olmalı.");
        }

        if (status is { Length: > 0 } && status is not (OpenFilter or ClosedFilter) && !Statuses.Contains(status))
        {
            return Problems.Invalid("status", "Bilinmeyen emir durumu.");
        }

        if (beforeId is not null && before is null)
        {
            return Problems.Invalid("beforeId", "beforeId yalnızca before ile birlikte kullanılabilir.");
        }

        var accountId = await accounts.EnsureAsync(user.GetUserId(), cancellationToken);
        var query = db.Orders.AsNoTracking().Where(o => o.AccountId == accountId);
        query = status switch
        {
            null or "" => query,
            OpenFilter => query.Where(o => o.Status == OrderStatuses.Open || o.Status == OrderStatuses.PartiallyFilled),
            ClosedFilter => query.Where(o => o.Status != OrderStatuses.Open && o.Status != OrderStatuses.PartiallyFilled),
            _ => query.Where(o => o.Status == status),
        };
        if (before is { } cursor)
        {
            query = beforeId is { } cursorId
                ? query.Where(o => EF.Functions.LessThan(ValueTuple.Create(o.CreatedAt, o.Id), ValueTuple.Create(cursor, cursorId)))
                : query.Where(o => o.CreatedAt < cursor);
        }

        var rows = await query.OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.Id).Take(take).ToListAsync(cancellationToken);
        return TypedResults.Ok(rows.Select(Responses.ToResponse).ToList());
    }

    private static async Task<IResult> GetAsync(Guid id, ClaimsPrincipal user, AccountOpener accounts, PaperDb db, CancellationToken cancellationToken)
    {
        var accountId = await accounts.EnsureAsync(user.GetUserId(), cancellationToken);
        var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == id && o.AccountId == accountId, cancellationToken);
        return order is null ? Problems.NotFound() : TypedResults.Ok(Responses.ToResponse(order));
    }
}
