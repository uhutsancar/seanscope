using System.Text;
using System.Text.Json;

namespace Terminal.Modules.Workspace;

// The layout is Dockview's serialised state. Only the panel map is inspected; the grid stays opaque to the server.
internal static class LayoutValidator
{
    public const int SupportedSchemaVersion = 1;
    private const int PanelIdMaxLength = 64;

    public static string? FindError(int schemaVersion, JsonElement layout)
    {
        if (schemaVersion != SupportedSchemaVersion)
        {
            return $"Yerleşim şema sürümü desteklenmiyor (desteklenen: {SupportedSchemaVersion}).";
        }

        if (layout.ValueKind != JsonValueKind.Object)
        {
            return "Yerleşim bir JSON nesnesi olmalı.";
        }

        if (Encoding.UTF8.GetByteCount(layout.GetRawText()) > Limits.LayoutMaxBytes)
        {
            return $"Yerleşim en fazla {Limits.LayoutMaxBytes / 1024} KB olabilir.";
        }

        if (!layout.TryGetProperty("panels", out var panels) || panels.ValueKind != JsonValueKind.Object)
        {
            return "Yerleşimde panel listesi yok.";
        }

        return FindPanelsError(panels);
    }

    private static string? FindPanelsError(JsonElement panels)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in panels.EnumerateObject())
        {
            if (ids.Count == Limits.PanelsPerWorkspace)
            {
                return $"Bir çalışma alanında en fazla {Limits.PanelsPerWorkspace} panel olabilir.";
            }

            if (!ids.Add(entry.Name))
            {
                return "Panel kimlikleri benzersiz olmalı.";
            }

            if (FindPanelError(entry.Name, entry.Value) is { } error)
            {
                return error;
            }
        }

        return null;
    }

    private static string? FindPanelError(string panelId, JsonElement panel)
    {
        if (!IsValidPanelId(panelId)
            || panel.ValueKind != JsonValueKind.Object
            || !panel.TryGetProperty("id", out var id)
            || id.ValueKind != JsonValueKind.String
            || id.GetString() != panelId)
        {
            return "Panel kimliği geçersiz.";
        }

        if (!panel.TryGetProperty("contentComponent", out var type)
            || type.ValueKind != JsonValueKind.String
            || !PanelCatalog.IsKnownType(type.GetString()!))
        {
            return "Bilinmeyen panel tipi.";
        }

        if (!panel.TryGetProperty("params", out var parameters)
            || parameters.ValueKind != JsonValueKind.Object
            || !parameters.TryGetProperty("linkGroup", out var linkGroup)
            || linkGroup.ValueKind != JsonValueKind.String
            || !PanelCatalog.LinkGroups.Contains(linkGroup.GetString()!))
        {
            return "Panel bağlantı grubu geçersiz.";
        }

        return parameters.TryGetProperty("settings", out var settings)
            && PanelCatalog.AreValidSettings(type.GetString()!, settings)
                ? null
                : "Panel ayarları geçersiz.";
    }

    private static bool IsValidPanelId(string id) =>
        id.Length is > 0 and <= PanelIdMaxLength && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}
