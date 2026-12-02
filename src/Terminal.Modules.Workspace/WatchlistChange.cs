using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Terminal.Contracts.Market;

namespace Terminal.Modules.Workspace;

internal readonly record struct WatchlistOutcome(bool IsChanged, IResult? Error);

// Every watchlist mutation loads the list under its advisory lock, so concurrent edits (two tabs adding the same
// symbol) run one after another and the version only ever moves forward by one per real change.
internal static class WatchlistChange
{
    public static readonly WatchlistOutcome Changed = new(true, null);
    public static readonly WatchlistOutcome Unchanged = new(false, null);

    public static WatchlistOutcome Reject(IResult error) => new(false, error);

    public static async Task<IResult> RunAsync(
        WorkspaceDb db,
        IInstrumentCatalog catalog,
        Guid id,
        Guid userId,
        Func<Watchlist, WatchlistOutcome> mutate,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await AdvisoryLock.ForWatchlistAsync(db, id, cancellationToken);
        var watchlist = await db.Watchlists
            .Include(w => w.Items)
            .FirstOrDefaultAsync(w => w.Id == id && w.UserId == userId, cancellationToken);
        if (watchlist is null)
        {
            return Problems.NotFound();
        }

        var outcome = mutate(watchlist);
        if (outcome.Error is not null)
        {
            return outcome.Error;
        }

        if (outcome.IsChanged)
        {
            watchlist.Version++;
            await db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        var responses = await WatchlistResponses.CreateAsync([watchlist], catalog, cancellationToken);
        return TypedResults.Ok(responses[0]);
    }
}

internal static class WatchlistResponses
{
    public static async Task<IReadOnlyList<WatchlistResponse>> CreateAsync(
        IReadOnlyList<Watchlist> lists,
        IInstrumentCatalog catalog,
        CancellationToken cancellationToken)
    {
        var ids = lists.SelectMany(l => l.Items).Select(i => i.InstrumentId).Distinct().ToList();
        var instruments = (await catalog.FindByIdsAsync(ids, cancellationToken)).ToDictionary(i => i.Id);
        return [.. lists.Select(list => Create(list, instruments))];
    }

    public static WatchlistResponse Create(Watchlist list, IReadOnlyDictionary<Guid, InstrumentRef> instruments) => new(
        list.Id,
        list.Name,
        list.Position,
        list.Version,
        [.. list.Items
            .OrderBy(i => i.Position)
            .Where(i => instruments.ContainsKey(i.InstrumentId))
            .Select(i => instruments[i.InstrumentId])]);
}
