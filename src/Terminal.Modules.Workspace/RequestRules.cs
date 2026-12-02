using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace Terminal.Modules.Workspace;

internal static class RequestRules
{
    public const string NameField = "name";

    public static string? NormalizeName(string? name)
    {
        var trimmed = name?.Trim();
        return trimmed is { Length: > 0 and <= Limits.NameMaxLength } && !trimmed.Any(char.IsControl) ? trimmed : null;
    }

    public static IResult InvalidName() =>
        Problems.Invalid(NameField, $"Ad 1 ile {Limits.NameMaxLength} karakter arasında olmalı.");

    // Accepts the bare version ("7") as well as entity-tag forms ("\"7\"", W/"7").
    public static bool TryReadIfMatch(HttpRequest request, out long version, out bool present)
    {
        version = 0;
        var raw = request.Headers[HeaderNames.IfMatch].ToString().Trim();
        present = raw.Length > 0;
        if (raw.StartsWith("W/", StringComparison.Ordinal))
        {
            raw = raw[2..];
        }

        return long.TryParse(raw.Trim('"'), NumberStyles.None, CultureInfo.InvariantCulture, out version);
    }
}
