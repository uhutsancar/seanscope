using System.Collections.Frozen;
using System.Text.Json;

namespace Terminal.Modules.Workspace;

// Server copy of the web panel registry's settings schemas (apps/web/src/workspace/panels/registry.ts).
internal static class PanelCatalog
{
    private static readonly FrozenSet<string> Intervals = FrozenSet.Create(StringComparer.Ordinal, "1m", "5m", "15m", "1h", "1d");
    private static readonly FrozenSet<string> ChartTypes = FrozenSet.Create(StringComparer.Ordinal, "candles", "hollow", "bars", "line", "area");
    private static readonly FrozenSet<string> OrderViews = FrozenSet.Create(StringComparer.Ordinal, "open", "history");

    public static readonly FrozenSet<string> LinkGroups = FrozenSet.Create(StringComparer.Ordinal, "none", "A", "B", "C", "D");

    private static readonly FrozenDictionary<string, Field[]> SettingsByType = new Dictionary<string, Field[]>(StringComparer.Ordinal)
    {
        ["watchlist"] = [new("watchlistId", IsNullableGuid)],
        ["chart"] = [new("instrumentId", IsNullableGuid), new("interval", OneOf(Intervals)), new("chartType", OneOf(ChartTypes))],
        ["orderEntry"] = [new("instrumentId", IsNullableGuid)],
        ["instrumentDetail"] = [new("instrumentId", IsNullableGuid)],
        ["orders"] = [new("view", OneOf(OrderViews))],
        ["positions"] = [],
        ["balances"] = [],
        ["fills"] = [],
        ["alerts"] = [],
    }.ToFrozenDictionary(StringComparer.Ordinal);

    public static bool IsKnownType(string type) => SettingsByType.ContainsKey(type);

    // Settings must hold exactly the fields of their type, each valid, none repeated.
    public static bool AreValidSettings(string type, JsonElement settings)
    {
        if (!SettingsByType.TryGetValue(type, out var fields) || settings.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var seen = 0;
        foreach (var property in settings.EnumerateObject())
        {
            var index = IndexOf(fields, property.Name);
            if (index < 0 || (seen & (1 << index)) != 0 || !fields[index].IsValid(property.Value))
            {
                return false;
            }

            seen |= 1 << index;
        }

        return seen == (1 << fields.Length) - 1;
    }

    private static int IndexOf(Field[] fields, string name)
    {
        for (var i = 0; i < fields.Length; i++)
        {
            if (fields[i].Name == name)
            {
                return i;
            }
        }

        return -1;
    }

    private static bool IsNullableGuid(JsonElement value) =>
        value.ValueKind == JsonValueKind.Null
        || (value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out _));

    private static Func<JsonElement, bool> OneOf(FrozenSet<string> allowed) => value =>
        value.ValueKind == JsonValueKind.String && allowed.Contains(value.GetString()!);

    private readonly record struct Field(string Name, Func<JsonElement, bool> IsValid);
}
