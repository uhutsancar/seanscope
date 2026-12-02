using System.Net;
using System.Net.Http.Json;
using Shouldly;
using Terminal.Contracts.Market;
using Terminal.IntegrationTests.Infrastructure;
using Terminal.Modules.Workspace;
using Xunit;

namespace Terminal.IntegrationTests;

public sealed class WatchlistTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Adding_the_same_symbol_twice_keeps_a_single_item()
    {
        using var session = await api.CreateSignedInSessionAsync(Ct);
        var list = await FavouritesAsync(session);
        var thyao = await FindAsync(session, "THYAO");

        var first = await AddAsync(session, list.Id, thyao.Id);
        var second = await AddAsync(session, list.Id, thyao.Id);

        first.Items.ShouldHaveSingleItem().Code.ShouldBe("BIST:THYAO");
        second.Items.ShouldHaveSingleItem();
        second.Version.ShouldBe(first.Version);
    }

    [Fact]
    public async Task Concurrent_adds_of_the_same_symbol_keep_a_single_item()
    {
        using var session = await api.CreateSignedInSessionAsync(Ct);
        var list = await FavouritesAsync(session);
        var aapl = await FindAsync(session, "AAPL");
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var adds = Enumerable.Range(0, 4).Select(async _ =>
        {
            await start.Task;
            using var response = await session.PostAsync(ItemsOf(list.Id), new { instrumentId = aapl.Id }, Ct);
            return response.StatusCode;
        }).ToList();
        start.SetResult();

        (await Task.WhenAll(adds)).ShouldAllBe(status => status == HttpStatusCode.OK);
        var stored = await FavouritesAsync(session);
        stored.Items.ShouldHaveSingleItem().Symbol.ShouldBe("AAPL");
        stored.Version.ShouldBe(list.Version + 1);
    }

    [Fact]
    public async Task Items_keep_their_order_and_can_be_reordered_and_removed()
    {
        using var session = await api.CreateSignedInSessionAsync(Ct);
        var list = await FavouritesAsync(session);
        var thyao = await FindAsync(session, "THYAO");
        var aapl = await FindAsync(session, "AAPL");
        await AddAsync(session, list.Id, thyao.Id);
        await AddAsync(session, list.Id, aapl.Id);

        using var reordered = await session.PutAsync(ItemsOf(list.Id), new { instrumentIds = new[] { aapl.Id, thyao.Id } }, null, Ct);
        reordered.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await FavouritesAsync(session)).Items.Select(i => i.Symbol).ShouldBe(["AAPL", "THYAO"]);

        using var removed = await session.DeleteAsync($"{ItemsOf(list.Id)}/{aapl.Id}", Ct);
        removed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await FavouritesAsync(session)).Items.ShouldHaveSingleItem().Symbol.ShouldBe("THYAO");
    }

    [Fact]
    public async Task A_reorder_that_is_not_a_permutation_of_the_items_is_rejected()
    {
        using var session = await api.CreateSignedInSessionAsync(Ct);
        var list = await FavouritesAsync(session);
        var thyao = await FindAsync(session, "THYAO");
        await AddAsync(session, list.Id, thyao.Id);

        using var response = await session.PutAsync(ItemsOf(list.Id), new { instrumentIds = new[] { thyao.Id, thyao.Id } }, null, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.ReadProblemAsync(Ct)).Code().ShouldBe("validation_failed");
    }

    [Fact]
    public async Task Unknown_instrument_is_rejected()
    {
        using var session = await api.CreateSignedInSessionAsync(Ct);
        var list = await FavouritesAsync(session);

        using var response = await session.PostAsync(ItemsOf(list.Id), new { instrumentId = Guid.NewGuid() }, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.ReadProblemAsync(Ct)).Code().ShouldBe("validation_failed");
    }

    [Fact]
    public async Task Watchlists_can_be_created_renamed_and_deleted_but_not_the_last_one()
    {
        using var session = await api.CreateSignedInSessionAsync(Ct);
        var favourites = await FavouritesAsync(session);
        using var created = await session.PostAsync("/api/watchlists", new { name = "Bankalar" }, Ct);
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var banks = (await created.Content.ReadFromJsonAsync<WatchlistResponse>(Ct))!;

        using var renamed = await session.PutAsync($"/api/watchlists/{banks.Id}", new { name = "Banka hisseleri" }, null, Ct);
        (await renamed.Content.ReadFromJsonAsync<WatchlistResponse>(Ct))!.Name.ShouldBe("Banka hisseleri");

        using var deleted = await session.DeleteAsync($"/api/watchlists/{banks.Id}", Ct);
        deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        using var last = await session.DeleteAsync($"/api/watchlists/{favourites.Id}", Ct);
        last.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Another_users_watchlist_answers_404()
    {
        using var owner = await api.CreateSignedInSessionAsync(Ct);
        using var stranger = await api.CreateSignedInSessionAsync(Ct);
        var list = await FavouritesAsync(owner);
        var thyao = await FindAsync(owner, "THYAO");

        using var add = await stranger.PostAsync(ItemsOf(list.Id), new { instrumentId = thyao.Id }, Ct);
        using var rename = await stranger.PutAsync($"/api/watchlists/{list.Id}", new { name = "x" }, null, Ct);
        using var delete = await stranger.DeleteAsync($"/api/watchlists/{list.Id}", Ct);

        foreach (var response in new[] { add, rename, delete })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await response.ReadProblemAsync(Ct)).Code().ShouldBe("not_found");
        }

        (await FavouritesAsync(owner)).Items.ShouldBeEmpty();
    }

    private static string ItemsOf(Guid listId) => $"/api/watchlists/{listId}/items";

    private static async Task<WatchlistResponse> FavouritesAsync(ApiSession session) =>
        (await session.GetJsonAsync<List<WatchlistResponse>>("/api/watchlists", Ct)).Single(l => l.Name == "Favoriler");

    private static async Task<InstrumentRef> FindAsync(ApiSession session, string symbol) =>
        (await session.GetJsonAsync<List<InstrumentRef>>($"/api/instruments?q={symbol}", Ct)).First(i => i.Symbol == symbol);

    private static async Task<WatchlistResponse> AddAsync(ApiSession session, Guid listId, Guid instrumentId)
    {
        using var response = await session.PostAsync(ItemsOf(listId), new { instrumentId }, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<WatchlistResponse>(Ct))!;
    }
}
