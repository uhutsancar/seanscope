using System.Text.Json.Nodes;

namespace Terminal.IntegrationTests.Infrastructure;

// Minimal Dockview-shaped layouts. The server inspects only the panel map, so the grid stays a stub.
public static class TestLayouts
{
    public static JsonObject WithPanels(params JsonObject[] panels)
    {
        var map = new JsonObject();
        foreach (var panel in panels)
        {
            map[panel["id"]!.GetValue<string>()] = panel;
        }

        return new JsonObject
        {
            ["grid"] = new JsonObject
            {
                ["root"] = new JsonObject { ["type"] = "branch", ["data"] = new JsonArray() },
                ["width"] = 1200,
                ["height"] = 800,
                ["orientation"] = "HORIZONTAL",
            },
            ["panels"] = map,
        };
    }

    public static JsonObject Charts(int count) =>
        WithPanels([.. Enumerable.Range(1, count).Select(i => Chart($"chart-{i}"))]);

    public static JsonObject Chart(string id, string interval = "5m", string linkGroup = "A") =>
        Panel(id, "chart", linkGroup, new JsonObject
        {
            ["instrumentId"] = null,
            ["interval"] = interval,
            ["chartType"] = "candles",
        });

    public static JsonObject Panel(string id, string type, string linkGroup, JsonObject settings) => new()
    {
        ["id"] = id,
        ["contentComponent"] = type,
        ["title"] = type,
        ["params"] = new JsonObject { ["linkGroup"] = linkGroup, ["settings"] = settings },
    };

    public static object Body(JsonObject layout) => new { layoutSchemaVersion = 1, layout };
}
