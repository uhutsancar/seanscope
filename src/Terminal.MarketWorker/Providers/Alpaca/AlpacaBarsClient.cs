using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using Terminal.Contracts.Market;

namespace Terminal.MarketWorker.Providers.Alpaca;

internal sealed record AlpacaBar(
    [property: JsonPropertyName("t")] DateTimeOffset Time,
    [property: JsonPropertyName("o")] decimal Open,
    [property: JsonPropertyName("h")] decimal High,
    [property: JsonPropertyName("l")] decimal Low,
    [property: JsonPropertyName("c")] decimal Close,
    [property: JsonPropertyName("v")] decimal Volume,
    [property: JsonPropertyName("n")] int TradeCount);

internal sealed record AlpacaBarsPage(
    [property: JsonPropertyName("bars")] Dictionary<string, List<AlpacaBar>>? Bars,
    [property: JsonPropertyName("next_page_token")] string? NextPageToken);

[JsonSerializable(typeof(AlpacaBarsPage))]
internal sealed partial class AlpacaJsonContext : JsonSerializerContext;

public sealed class AlpacaHttpException(HttpStatusCode status)
    : InvalidOperationException($"Alpaca answered {(int)status}.")
{
    public HttpStatusCode Status { get; } = status;
}

/// <summary>
/// GET /v2/stocks/bars for several symbols at once (plan-05 §4). Every page is its own request and costs one budget
/// right; the parameters are fixed: feed=iex (no SIP history mixed into IEX), adjustment=raw, limit=10000.
/// </summary>
internal sealed class AlpacaBarsClient(IHttpClientFactory http, IOptions<AlpacaOptions> options)
{
    public const int PageLimit = BackfillRanges.BarsPerPage;

    public static string Timeframe(string interval) => interval switch
    {
        BarIntervals.OneMinute => "1Min",
        BarIntervals.OneDay => "1Day",
        _ => throw new ArgumentOutOfRangeException(nameof(interval), interval, "Only 1m and 1d are fetched; the rest are derived."),
    };

    public async Task<AlpacaBarsPage> GetPageAsync(
        IReadOnlyList<string> symbols,
        string interval,
        DateTimeOffset from,
        DateTimeOffset to,
        string? pageToken,
        CancellationToken cancellationToken)
    {
        var query = new List<string>
        {
            $"symbols={Uri.EscapeDataString(string.Join(',', symbols))}",
            $"timeframe={Timeframe(interval)}",
            $"start={Uri.EscapeDataString(from.UtcDateTime.ToString("O", CultureInfo.InvariantCulture))}",
            $"end={Uri.EscapeDataString(to.UtcDateTime.ToString("O", CultureInfo.InvariantCulture))}",
            $"limit={PageLimit}",
            "adjustment=raw",
            $"feed={options.Value.Feed}",
            "sort=asc",
        };
        if (pageToken is not null)
        {
            query.Add($"page_token={Uri.EscapeDataString(pageToken)}");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, $"v2/stocks/bars?{string.Join('&', query)}");
        request.Headers.Add("APCA-API-KEY-ID", options.Value.KeyId);
        request.Headers.Add("APCA-API-SECRET-KEY", options.Value.SecretKey);
        request.Options.Set(BudgetHandler.Endpoint, "stocks-bars");
        using var response = await http.CreateClient(ProviderClients.Alpaca).SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new AlpacaHttpException(response.StatusCode);
        }

        var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        return JsonSerializer.Deserialize(body, AlpacaJsonContext.Default.AlpacaBarsPage)
            ?? throw new JsonException("Alpaca returned an empty bars page.");
    }
}
