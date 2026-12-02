using System.Text.Json;
using Shouldly;
using Terminal.Modules.Workspace;
using Xunit;

namespace Terminal.UnitTests;

public sealed class LayoutValidatorTests
{
    private const string Uuid = "0199b6a1-7c3e-7000-8000-000000000001";

    [Fact]
    public void A_layout_with_every_panel_type_is_valid()
    {
        var layout = Layout(
            Panel("w", "watchlist", "A", $$"""{"watchlistId":null}"""),
            Panel("c", "chart", "A", $$"""{"instrumentId":"{{Uuid}}","interval":"1d","chartType":"line"}"""),
            Panel("o", "orderEntry", "B", """{"instrumentId":null}"""),
            Panel("d", "instrumentDetail", "none", """{"instrumentId":null}"""),
            Panel("h", "orders", "none", """{"view":"history"}"""),
            Panel("p", "positions", "none", "{}"),
            Panel("b", "balances", "none", "{}"),
            Panel("f", "fills", "none", "{}"));

        LayoutValidator.FindError(1, layout).ShouldBeNull();
    }

    [Theory]
    [InlineData("chart", """{"instrumentId":null,"interval":"5m"}""")]
    [InlineData("chart", """{"instrumentId":null,"interval":"5m","chartType":"candles","extra":1}""")]
    [InlineData("chart", """{"instrumentId":"not-a-guid","interval":"5m","chartType":"candles"}""")]
    [InlineData("chart", """{"instrumentId":null,"instrumentId":null,"interval":"5m"}""")]
    [InlineData("orders", """{"view":"all"}""")]
    [InlineData("positions", """{"filter":"x"}""")]
    [InlineData("watchlist", "[]")]
    public void Settings_must_match_the_panel_types_schema_exactly(string type, string settings) =>
        LayoutValidator.FindError(1, Layout(Panel("x", type, "none", settings))).ShouldBe("Panel ayarları geçersiz.");

    [Theory]
    [InlineData("E")]
    [InlineData("a")]
    [InlineData("")]
    public void Unknown_link_groups_are_rejected(string group) =>
        LayoutValidator.FindError(1, Layout(Panel("x", "positions", group, "{}"))).ShouldBe("Panel bağlantı grubu geçersiz.");

    [Fact]
    public void Duplicate_panel_keys_are_rejected()
    {
        var panel = Panel("x", "positions", "none", "{}");
        var layout = Parse("{\"panels\":{\"x\":" + panel + ",\"x\":" + panel + "}}");

        LayoutValidator.FindError(1, layout).ShouldBe("Panel kimlikleri benzersiz olmalı.");
    }

    [Theory]
    [InlineData("has space")]
    [InlineData("../etc")]
    public void Panel_ids_are_limited_to_safe_characters(string id) =>
        LayoutValidator.FindError(1, Layout(Panel(id, "positions", "none", "{}"))).ShouldBe("Panel kimliği geçersiz.");

    [Fact]
    public void Exactly_twenty_panels_pass_and_twenty_one_fail()
    {
        string[] Many(int count) => [.. Enumerable.Range(0, count).Select(i => Panel($"p{i}", "fills", "none", "{}"))];

        LayoutValidator.FindError(1, Layout(Many(20))).ShouldBeNull();
        LayoutValidator.FindError(1, Layout(Many(21))).ShouldNotBeNull().ShouldContain("20");
    }

    [Fact]
    public void Layouts_over_256_kilobytes_are_rejected_before_their_panels_are_read()
    {
        var padding = new string('x', 256 * 1024);
        var layout = Parse($$"""{"grid":{"padding":"{{padding}}"},"panels":{} }""");

        LayoutValidator.FindError(1, layout).ShouldNotBeNull().ShouldContain("256 KB");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Only_the_supported_schema_version_is_accepted(int version) =>
        LayoutValidator.FindError(version, Layout()).ShouldNotBeNull().ShouldContain("şema sürümü");

    private static string Panel(string id, string type, string linkGroup, string settings) =>
        $$$"""{"id":"{{{id}}}","contentComponent":"{{{type}}}","title":"t","params":{"linkGroup":"{{{linkGroup}}}","settings":{{{settings}}}}}""";

    private static JsonElement Layout(params string[] panels)
    {
        var entries = panels.Select(p => $"\"{JsonDocument.Parse(p).RootElement.GetProperty("id").GetString()}\":{p}");
        return Parse("{\"grid\":{},\"panels\":{" + string.Join(",", entries) + "}}");
    }

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;
}
