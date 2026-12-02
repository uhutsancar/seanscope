using System.Collections.Frozen;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Terminal.Contracts.Identity;
using Terminal.Contracts.Market;

namespace Terminal.Modules.Workspace;

internal static class WatchlistEndpoints
{
    private const string InstrumentField = "instrumentId";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var watchlists = endpoints.MapGroup("/api/watchlists").RequireAuthorization();
        watchlists.MapGet("/", ListAsync);
        watchlists.MapPost("/", CreateAsync);
        watchlists.MapPut("/{id:guid}", RenameAsync);
        watchlists.MapDelete("/{id:guid}", DeleteAsync);
        watchlists.MapPost("/{id:guid}/items", AddItemAsync);
        watchlists.MapPut("/{id:guid}/items", ReorderAsync);
        watchlists.MapDelete("/{id:guid}/items/{instrumentId:guid}", RemoveItemAsync);
    }

    private static async Task<IResult> ListAsync(
        ClaimsPrincipal user,
        WorkspaceDb db,
        IInstrumentCatalog catalog,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        await DefaultResources.EnsureAsync(db, userId, time, cancellationToken);
        var lists = await db.Watchlists.AsNoTracking()
            .Where(w => w.UserId == userId)
            .OrderBy(w => w.Position).ThenBy(w => w.Id)
            .Take(Limits.WatchlistsPerUser)
            .Include(w => w.Items.OrderBy(i => i.Position))
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(await WatchlistResponses.CreateAsync(lists, catalog, cancellationToken));
    }

    private static async Task<IResult> CreateAsync(
        NameRequest request,
        ClaimsPrincipal user,
        WorkspaceDb db,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (RequestRules.NormalizeName(request.Name) is not { } name)
        {
            return RequestRules.InvalidName();
        }

        var userId = user.GetUserId();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await AdvisoryLock.ForUserAsync(db, userId, cancellationToken);
        var owned = db.Watchlists.Where(w => w.UserId == userId);
        if (await owned.CountAsync(cancellationToken) >= Limits.WatchlistsPerUser)
        {
            return Problems.Invalid(RequestRules.NameField, $"En fazla {Limits.WatchlistsPerUser} takip listesi açılabilir.");
        }

        var position = (await owned.MaxAsync(w => (int?)w.Position, cancellationToken) ?? -1) + 1;
        var watchlist = DefaultResources.NewWatchlist(userId, name, position, time.GetUtcNow());
        db.Watchlists.Add(watchlist);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        var response = WatchlistResponses.Create(watchlist, FrozenDictionary<Guid, InstrumentRef>.Empty);
        return TypedResults.Created($"/api/watchlists/{watchlist.Id}", response);
    }

    private static Task<IResult> RenameAsync(
        Guid id,
        NameRequest request,
        ClaimsPrincipal user,
        WorkspaceDb db,
        IInstrumentCatalog catalog,
        CancellationToken cancellationToken)
    {
        if (RequestRules.NormalizeName(request.Name) is not { } name)
        {
            return Task.FromResult(RequestRules.InvalidName());
        }

        return WatchlistChange.RunAsync(db, catalog, id, user.GetUserId(), watchlist =>
        {
            watchlist.Name = name;
            return WatchlistChange.Changed;
        }, cancellationToken);
    }

    private static async Task<IResult> DeleteAsync(Guid id, ClaimsPrincipal user, WorkspaceDb db, CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await AdvisoryLock.ForUserAsync(db, userId, cancellationToken);
        var owned = db.Watchlists.Where(w => w.UserId == userId);
        if (!await owned.AnyAsync(w => w.Id == id, cancellationToken))
        {
            return Problems.NotFound();
        }

        if (await owned.CountAsync(cancellationToken) == 1)
        {
            return Problems.Invalid("id", "Son takip listesi silinemez.");
        }

        await owned.Where(w => w.Id == id).ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> AddItemAsync(
        Guid id,
        AddWatchlistItemRequest request,
        ClaimsPrincipal user,
        WorkspaceDb db,
        IInstrumentCatalog catalog,
        CancellationToken cancellationToken)
    {
        if (request.InstrumentId is not { } instrumentId
            || (await catalog.FindByIdsAsync([instrumentId], cancellationToken)).Count == 0)
        {
            return Problems.Invalid(InstrumentField, "Bilinmeyen enstrüman.");
        }

        return await WatchlistChange.RunAsync(db, catalog, id, user.GetUserId(), watchlist =>
        {
            if (watchlist.Items.Exists(i => i.InstrumentId == instrumentId))
            {
                return WatchlistChange.Unchanged;
            }

            if (watchlist.Items.Count >= Limits.SymbolsPerWatchlist)
            {
                return WatchlistChange.Reject(Problems.Invalid(
                    InstrumentField, $"Bir listede en fazla {Limits.SymbolsPerWatchlist} sembol olabilir."));
            }

            var position = watchlist.Items.Count == 0 ? 0 : watchlist.Items.Max(i => i.Position) + 1;
            watchlist.Items.Add(new WatchlistItem { WatchlistId = watchlist.Id, InstrumentId = instrumentId, Position = position });
            return WatchlistChange.Changed;
        }, cancellationToken);
    }

    private static Task<IResult> RemoveItemAsync(
        Guid id,
        Guid instrumentId,
        ClaimsPrincipal user,
        WorkspaceDb db,
        IInstrumentCatalog catalog,
        CancellationToken cancellationToken) =>
        WatchlistChange.RunAsync(db, catalog, id, user.GetUserId(), watchlist =>
            watchlist.Items.RemoveAll(i => i.InstrumentId == instrumentId) > 0 ? WatchlistChange.Changed : WatchlistChange.Unchanged,
            cancellationToken);

    private static Task<IResult> ReorderAsync(
        Guid id,
        ReorderWatchlistRequest request,
        ClaimsPrincipal user,
        WorkspaceDb db,
        IInstrumentCatalog catalog,
        CancellationToken cancellationToken) =>
        WatchlistChange.RunAsync(db, catalog, id, user.GetUserId(), watchlist =>
        {
            var order = request.InstrumentIds ?? [];
            var positions = watchlist.Items.ToDictionary(i => i.InstrumentId);
            if (order.Count != positions.Count || order.Distinct().Count() != order.Count || !order.All(positions.ContainsKey))
            {
                return WatchlistChange.Reject(Problems.Invalid(
                    "instrumentIds", "Sıralama listedeki sembollerin tamamını bir kez içermeli."));
            }

            for (var i = 0; i < order.Count; i++)
            {
                positions[order[i]].Position = i;
            }

            return WatchlistChange.Changed;
        }, cancellationToken);
}
