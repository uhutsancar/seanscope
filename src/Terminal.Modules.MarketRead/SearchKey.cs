using System.Globalization;
using System.Text;

namespace Terminal.Modules.MarketRead;

// Folds case and Turkish/Latin diacritics so "GARANTİ", "garanti" and "Garantı" all match the same row.
internal static class SearchKey
{
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }

        var builder = new StringBuilder(value.Length);
        var pendingSpace = false;
        foreach (var c in value.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (!char.IsLetterOrDigit(c))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            // Dotless ı has no decomposition, so it is folded explicitly; invariant lowering maps I to i.
            builder.Append(c == 'ı' ? 'i' : char.ToLowerInvariant(c));
        }

        return builder.ToString();
    }

    // A leading space lets "contains ' ' + key" act as a prefix match on every word of the symbol and the name.
    public static string ForText(string symbol, string name) => $" {Normalize(symbol)} {Normalize(name)}";
}
