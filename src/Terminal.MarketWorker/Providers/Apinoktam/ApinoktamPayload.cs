using System.Text.Json;

namespace Terminal.MarketWorker.Providers.Apinoktam;

internal sealed record ApinoktamQuote(string Symbol, decimal Last, decimal? Bid, decimal? Ask, decimal? ChangePct, DateTimeOffset? ExchangeTime);

internal sealed record RejectedItem(string Raw, string Error);

internal sealed record ApinoktamSnapshot(IReadOnlyList<ApinoktamQuote> Quotes, IReadOnlyList<RejectedItem> Rejected);

/// <summary>
/// GET /v1/bist body, as recorded from the live API on 2026-11-28 (tests/.../fixtures/apinoktam-bist.json):
/// {"data":[{"sembol","fiyat","oncekiKapanis","degisimYuzde","paraBirimi"}]}. There is no bid, ask or data time, so
/// a snapshot carries only the receive time (plan-05 §3: exchangeTime stays null).
/// </summary>
internal static class ApinoktamPayload
{
    private const int MaxSymbolLength = 16;

    public static (ApinoktamSnapshot? Snapshot, string? Error) Parse(ReadOnlyMemory<byte> body)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException exception)
        {
            return (null, $"invalid JSON: {exception.Message}");
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Array)
            {
                return (null, "expected an object with a data array");
            }

            var quotes = new List<ApinoktamQuote>(data.GetArrayLength());
            var rejected = new List<RejectedItem>();
            foreach (var item in data.EnumerateArray())
            {
                var (quote, error) = ReadItem(item);
                if (quote is null)
                {
                    rejected.Add(new RejectedItem(item.GetRawText(), error!));
                }
                else
                {
                    quotes.Add(quote);
                }
            }

            return (new ApinoktamSnapshot(quotes, rejected), null);
        }
    }

    private static (ApinoktamQuote? Quote, string? Error) ReadItem(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return (null, "item is not an object");
        }

        if (!item.TryGetProperty("sembol", out var symbol) || symbol.ValueKind != JsonValueKind.String
            || symbol.GetString() is not { Length: > 0 and <= MaxSymbolLength } code)
        {
            return (null, "sembol missing or invalid");
        }

        if (Decimal(item, "fiyat") is not { } price || price <= 0)
        {
            return (null, "fiyat missing or not positive");
        }

        return (new ApinoktamQuote(code, price, null, null, Decimal(item, "degisimYuzde"), null), null);
    }

    private static decimal? Decimal(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number)
            ? number
            : null;
}
