using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Terminal.Contracts;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.Modules.MarketRead.MarketData;

namespace Terminal.Modules.MarketRead.Providers;

public sealed record MarketFeedDto(string Market, string Provider, string Feed);

public sealed record ProviderStatusDto(
    string Provider,
    bool Active,
    IReadOnlyList<string> Markets,
    int? RequestLimit,
    int? Remaining,
    string Status,
    string? Reason,
    DateTimeOffset? BlockedUntil,
    DateTimeOffset? LastSuccessAt,
    DateTimeOffset? LastDataAt,
    DateTimeOffset? LastErrorAt,
    int? LiveSymbols,
    int? LiveLimit);

public sealed record ProvidersResponse(string Mode, IReadOnlyList<MarketFeedDto> Markets, IReadOnlyList<ProviderStatusDto> Providers);

public sealed record PriceSampleDto(long Time, string Price);

/// <summary>
/// plan-05 §5 "Veri kaynakları": everything comes from this installation's own records (budget counters, provider
/// state, the stream leader's heartbeat). Nothing here asks a provider, so the remaining budget is the app's own
/// count, not the credit the provider's panel shows.
/// </summary>
internal static class ProviderStatusEndpoints
{
    private const int DefaultSampleLimit = 500;
    private const int MaxSampleLimit = 1000;
    private static readonly string[] RealProviders = [ProviderNames.Apinoktam, ProviderNames.Alpaca];

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/providers", GetAsync).RequireAuthorization();
        endpoints.MapGet("/api/price-samples", GetSamplesAsync).RequireAuthorization();
    }

    private static async Task<IResult> GetAsync(
        MarketReadDb db,
        FeedStatusMonitor monitor,
        IOptions<MarketModeOptions> options,
        CancellationToken cancellationToken)
    {
        var mode = options.Value;
        var budgets = await db.ProviderBudgets.AsNoTracking().Where(b => b.Scope == mode.BudgetScope).ToListAsync(cancellationToken);
        var states = await db.ProviderStates.AsNoTracking().Where(s => s.Scope == mode.BudgetScope).ToListAsync(cancellationToken);
        var markets = new[] { Markets.Bist, Markets.Us }.Select(m => new MarketFeedDto(m, mode.ProviderFor(m), mode.FeedFor(m))).ToList();
        var providers = RealProviders.Select(provider =>
        {
            var budget = budgets.Find(b => b.Provider == provider);
            var state = states.Find(s => s.Provider == provider);
            var served = markets.Where(m => m.Provider == provider).Select(m => m.Market).ToList();
            var feed = served.Count > 0 ? monitor.For(served[0]) : null;
            return new ProviderStatusDto(
                provider,
                served.Count > 0,
                served,
                budget?.RequestLimit,
                budget is null ? null : budget.RequestLimit - budget.UsedRequests,
                budget is { } b && b.UsedRequests >= b.RequestLimit ? ProviderReasonCodes.BudgetExhausted : state?.Status ?? "ok",
                state?.Reason,
                state?.BlockedUntil,
                state?.LastSuccessAt,
                state?.LastDataAt,
                state?.LastErrorAt,
                feed?.LiveSymbols,
                feed?.LiveLimit);
        }).ToList();
        return TypedResults.Ok(new ProvidersResponse(mode.Mode, markets, providers));
    }

    /// <summary>plan-05 §3: the sampled apinoktam price line, oldest first; never shown as candles.</summary>
    private static async Task<IResult> GetSamplesAsync(Guid? instrumentId, int? limit, MarketReadDb db, CancellationToken cancellationToken)
    {
        var take = limit ?? DefaultSampleLimit;
        if (instrumentId is not { } id || take is < 1 or > MaxSampleLimit)
        {
            return TypedResults.ValidationProblem(
                new Dictionary<string, string[]>(StringComparer.Ordinal) { ["instrumentId"] = [$"instrumentId gerekli, limit 1 ile {MaxSampleLimit} arasında olmalı."] },
                extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = ErrorCodes.ValidationFailed });
        }

        var newestFirst = await db.PriceSamples.AsNoTracking()
            .Where(s => s.InstrumentId == id && s.Feed == Feeds.ApinoktamSnapshot)
            .OrderByDescending(s => s.SampledAt)
            .Take(take)
            .Select(s => new { s.SampledAt, s.ExchangeTime, s.Price })
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(newestFirst
            .Select(s => new PriceSampleDto((s.ExchangeTime ?? s.SampledAt).ToUnixTimeSeconds(), MarketFanoutText(s.Price)))
            .DistinctBy(s => s.Time)
            .OrderBy(s => s.Time)
            .ToList());
    }

    private static string MarketFanoutText(decimal value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
