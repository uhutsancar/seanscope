using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Terminal.Contracts;
using Terminal.Contracts.Market;

namespace Terminal.Modules.MarketRead;

internal static class InstrumentEndpoints
{
    private const int DefaultLimit = 20;
    private const int MaxLimit = 50;
    private const int MaxQueryLength = 64;

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var instruments = endpoints.MapGroup("/api/instruments").RequireAuthorization();
        instruments.MapGet("/", SearchAsync);
        instruments.MapGet("/{id:guid}", GetAsync);
    }

    private static async Task<IResult> SearchAsync(
        string? q,
        string? market,
        int? limit,
        MarketReadDb db,
        CancellationToken cancellationToken)
    {
        var take = limit ?? DefaultLimit;
        var marketCode = string.IsNullOrEmpty(market) ? null : ParseMarket(market);
        if (FindSearchError(q, market, marketCode, take) is { } error)
        {
            return error;
        }

        var query = db.Instruments.AsNoTracking();
        if (marketCode is not null)
        {
            query = query.Where(i => i.Market == marketCode);
        }

        var key = SearchKey.Normalize(q);
        if (key.Length > 0)
        {
            var wordPrefix = " " + key;
            query = query.Where(i => i.SearchText.Contains(wordPrefix));
        }

        var results = await query
            .OrderByDescending(i => i.SearchSymbol.StartsWith(key))
            .ThenBy(i => i.Market)
            .ThenBy(i => i.Symbol)
            .Take(take)
            .Select(i => new InstrumentRef(i.Id, i.Code, i.Symbol, i.Market, i.Name, i.Currency))
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(results);
    }

    private static async Task<IResult> GetAsync(Guid id, MarketReadDb db, CancellationToken cancellationToken)
    {
        var instrument = await db.Instruments.AsNoTracking()
            .Where(i => i.Id == id)
            .Select(i => new InstrumentRef(i.Id, i.Code, i.Symbol, i.Market, i.Name, i.Currency))
            .FirstOrDefaultAsync(cancellationToken);
        return instrument is null
            ? TypedResults.Problem(
                statusCode: StatusCodes.Status404NotFound,
                title: "Enstrüman bulunamadı.",
                extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = ErrorCodes.NotFound })
            : TypedResults.Ok(instrument);
    }

    private static ValidationProblem? FindSearchError(string? q, string? market, string? marketCode, int take)
    {
        if (take is < 1 or > MaxLimit)
        {
            return Invalid("limit", $"limit 1 ile {MaxLimit} arasında olmalı.");
        }

        if (q?.Length > MaxQueryLength)
        {
            return Invalid("q", $"Arama en fazla {MaxQueryLength} karakter olabilir.");
        }

        return !string.IsNullOrEmpty(market) && marketCode is null
            ? Invalid("market", "Piyasa BIST veya US olmalı.")
            : null;
    }

    private static string? ParseMarket(string market) =>
        market.ToUpperInvariant() switch
        {
            Markets.Bist => Markets.Bist,
            Markets.Us => Markets.Us,
            _ => null,
        };

    private static ValidationProblem Invalid(string field, string message) => TypedResults.ValidationProblem(
        new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] },
        title: "Gönderilen bilgiler geçersiz.",
        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = ErrorCodes.ValidationFailed });
}
