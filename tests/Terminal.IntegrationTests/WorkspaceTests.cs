using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Shouldly;
using Terminal.IntegrationTests.Infrastructure;
using Terminal.Modules.Workspace;
using Xunit;

namespace Terminal.IntegrationTests;

public sealed class WorkspaceTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task First_visit_creates_one_default_workspace_and_favourites_list()
    {
        using var session = await api.CreateSignedInSessionAsync(Ct);

        var first = await session.GetJsonAsync<List<WorkspaceSummary>>("/api/workspaces", Ct);
        var second = await session.GetJsonAsync<List<WorkspaceSummary>>("/api/workspaces", Ct);
        var lists = await session.GetJsonAsync<List<WatchlistResponse>>("/api/watchlists", Ct);

        first.ShouldHaveSingleItem().Name.ShouldBe("Ana çalışma alanı");
        second.ShouldHaveSingleItem().Id.ShouldBe(first[0].Id);
        lists.ShouldHaveSingleItem().Name.ShouldBe("Favoriler");
    }

    [Fact]
    public async Task Concurrent_first_requests_still_create_a_single_default_workspace_and_list()
    {
        using var session = await api.CreateSignedInSessionAsync(Ct);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string[] paths = ["/api/workspaces", "/api/workspaces", "/api/watchlists", "/api/watchlists"];

        var requests = paths.Select(async path =>
        {
            await start.Task;
            using var response = await session.GetAsync(path, Ct);
            return response.StatusCode;
        }).ToList();
        start.SetResult();

        (await Task.WhenAll(requests)).ShouldAllBe(status => status == HttpStatusCode.OK);
        (await session.GetJsonAsync<List<WorkspaceSummary>>("/api/workspaces", Ct)).Count.ShouldBe(1);
        (await session.GetJsonAsync<List<WatchlistResponse>>("/api/watchlists", Ct)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Workspace_can_be_created_read_saved_renamed_and_deleted()
    {
        using var session = await api.CreateSignedInSessionAsync(Ct);
        await DefaultWorkspaceAsync(session);
        var created = await CreateAsync(session, "İkinci ekran");
        created.Version.ShouldBe(1);
        created.Layout.ShouldBeNull();

        var layout = TestLayouts.Charts(2);
        using var saved = await session.PutAsync(PathOf(created.Id), TestLayouts.Body(layout), "1", Ct);
        saved.StatusCode.ShouldBe(HttpStatusCode.OK);
        var afterSave = (await saved.Content.ReadFromJsonAsync<WorkspaceResponse>(Ct))!;
        afterSave.Version.ShouldBe(2);
        JsonNode.DeepEquals(JsonNode.Parse(afterSave.Layout!.Value.GetRawText()), layout).ShouldBeTrue();

        using var renamed = await session.PutAsync(PathOf(created.Id), new { name = "Gece" }, "\"2\"", Ct);
        renamed.StatusCode.ShouldBe(HttpStatusCode.OK);
        var read = await session.GetJsonAsync<WorkspaceResponse>(PathOf(created.Id), Ct);
        read.Name.ShouldBe("Gece");
        read.Version.ShouldBe(3);
        read.Layout.ShouldNotBeNull();

        using var deleted = await session.DeleteAsync(PathOf(created.Id), Ct);
        deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        using var gone = await session.GetAsync(PathOf(created.Id), Ct);
        gone.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Save_with_a_stale_if_match_is_a_409_conflict_that_carries_the_current_workspace()
    {
        using var session = await api.CreateSignedInSessionAsync(Ct);
        var workspace = await DefaultWorkspaceAsync(session);
        using (var newerTab = await session.PutAsync(PathOf(workspace.Id), TestLayouts.Body(TestLayouts.Charts(1)), "1", Ct))
        {
            newerTab.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        using var staleTab = await session.PutAsync(PathOf(workspace.Id), TestLayouts.Body(TestLayouts.Charts(3)), "1", Ct);

        staleTab.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await staleTab.ReadProblemAsync(Ct);
        problem.Code().ShouldBe("workspace_version_conflict");
        var current = problem.GetProperty("current");
        current.GetProperty("version").GetInt64().ShouldBe(2);
        current.GetProperty("layout").GetProperty("panels").EnumerateObject().Count().ShouldBe(1);
        var stored = await session.GetJsonAsync<WorkspaceResponse>(PathOf(workspace.Id), Ct);
        stored.Layout!.Value.GetProperty("panels").EnumerateObject().Count().ShouldBe(1);
    }

    [Fact]
    public async Task Save_without_if_match_is_refused_with_428()
    {
        using var session = await api.CreateSignedInSessionAsync(Ct);
        var workspace = await DefaultWorkspaceAsync(session);

        using var response = await session.PutAsync(PathOf(workspace.Id), new { name = "Yeni ad" }, ifMatch: null, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.PreconditionRequired);
        (await response.ReadProblemAsync(Ct)).Code().ShouldBe("validation_failed");
    }

    [Fact]
    public async Task The_last_workspace_cannot_be_deleted()
    {
        using var session = await api.CreateSignedInSessionAsync(Ct);
        var workspace = await DefaultWorkspaceAsync(session);

        using var response = await session.DeleteAsync(PathOf(workspace.Id), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.ReadProblemAsync(Ct)).Code().ShouldBe("validation_failed");
    }

    [Fact]
    public async Task Another_users_workspace_answers_404_to_every_verb()
    {
        using var owner = await api.CreateSignedInSessionAsync(Ct);
        using var stranger = await api.CreateSignedInSessionAsync(Ct);
        var path = PathOf((await DefaultWorkspaceAsync(owner)).Id);

        using var read = await stranger.GetAsync(path, Ct);
        using var write = await stranger.PutAsync(path, new { name = "Ele geçir" }, "1", Ct);
        using var delete = await stranger.DeleteAsync(path, Ct);

        foreach (var response in new[] { read, write, delete })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await response.ReadProblemAsync(Ct)).Code().ShouldBe("not_found");
        }

        (await owner.GetJsonAsync<WorkspaceResponse>(path, Ct)).Version.ShouldBe(1);
    }

    public static TheoryData<string> InvalidLayouts => ["21 panels", "unknown type", "over 256 KB", "bad settings", "id mismatch"];

    [Theory]
    [MemberData(nameof(InvalidLayouts))]
    public async Task Invalid_layouts_are_rejected_and_nothing_is_stored(string kind)
    {
        using var session = await api.CreateSignedInSessionAsync(Ct);
        var workspace = await DefaultWorkspaceAsync(session);

        using var response = await session.PutAsync(PathOf(workspace.Id), TestLayouts.Body(InvalidLayout(kind)), "1", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var problem = await response.ReadProblemAsync(Ct);
        problem.Code().ShouldBe("validation_failed");
        problem.GetProperty("errors").TryGetProperty("layout", out _).ShouldBeTrue();
        (await session.GetJsonAsync<WorkspaceResponse>(PathOf(workspace.Id), Ct)).Version.ShouldBe(1);
    }

    [Fact]
    public async Task Unsupported_layout_schema_version_is_rejected()
    {
        using var session = await api.CreateSignedInSessionAsync(Ct);
        var workspace = await DefaultWorkspaceAsync(session);

        var body = new { layoutSchemaVersion = 99, layout = TestLayouts.Charts(1) };
        using var response = await session.PutAsync(PathOf(workspace.Id), body, "1", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.ReadProblemAsync(Ct)).Code().ShouldBe("validation_failed");
    }

    [Fact]
    public async Task Twenty_panels_are_accepted()
    {
        using var session = await api.CreateSignedInSessionAsync(Ct);
        var workspace = await DefaultWorkspaceAsync(session);

        using var response = await session.PutAsync(PathOf(workspace.Id), TestLayouts.Body(TestLayouts.Charts(20)), "1", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private static JsonObject InvalidLayout(string kind) => kind switch
    {
        "21 panels" => TestLayouts.Charts(21),
        "unknown type" => TestLayouts.WithPanels(TestLayouts.Panel("p1", "newsTicker", "none", new JsonObject())),
        "over 256 KB" => WithPadding(TestLayouts.Charts(1), 300 * 1024),
        "bad settings" => TestLayouts.WithPanels(TestLayouts.Chart("p1", interval: "7m")),
        "id mismatch" => MismatchedId(),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    private static JsonObject WithPadding(JsonObject layout, int bytes)
    {
        layout["grid"]!["padding"] = new string('x', bytes);
        return layout;
    }

    private static JsonObject MismatchedId()
    {
        var layout = TestLayouts.Charts(1);
        layout["panels"]!["chart-1"]!["id"] = "chart-2";
        return layout;
    }

    private static string PathOf(Guid id) => $"/api/workspaces/{id}";

    private static async Task<WorkspaceSummary> DefaultWorkspaceAsync(ApiSession session) =>
        (await session.GetJsonAsync<List<WorkspaceSummary>>("/api/workspaces", Ct))[0];

    private static async Task<WorkspaceResponse> CreateAsync(ApiSession session, string name)
    {
        using var response = await session.PostAsync("/api/workspaces", new { name }, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<WorkspaceResponse>(Ct))!;
    }
}
