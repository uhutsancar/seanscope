using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Terminal.Contracts.Market;

namespace Terminal.Modules.MarketRead.MarketData;

/// <summary>The tick table (ten rows) kept in memory for order validation, refreshed every few minutes.</summary>
internal sealed class TickSizeSource(IServiceScopeFactory scopes, TimeProvider time) : ITickSizeSource, IDisposable
{
    private static readonly TimeSpan RefreshAfter = TimeSpan.FromMinutes(5);
    private readonly SemaphoreSlim gate = new(1, 1);
    private TickSizeTable? table;
    private DateTimeOffset loadedAt;

    public async ValueTask<TickSizeTable> GetAsync(CancellationToken cancellationToken)
    {
        if (table is { } cached && time.GetUtcNow() - loadedAt < RefreshAfter)
        {
            return cached;
        }

        await gate.WaitAsync(cancellationToken);
        try
        {
            if (table is null || time.GetUtcNow() - loadedAt >= RefreshAfter)
            {
                await using var scope = scopes.CreateAsyncScope();
                var rules = await scope.ServiceProvider.GetRequiredService<MarketReadDb>().TickSizeRules.AsNoTracking()
                    .OrderBy(r => r.Market).ThenBy(r => r.PriceFrom)
                    .Select(r => new TickRule(r.Market, r.PriceFrom, r.PriceTo, r.Tick))
                    .ToListAsync(cancellationToken);
                table = new TickSizeTable(rules);
                loadedAt = time.GetUtcNow();
            }

            return table;
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose() => gate.Dispose();
}

internal sealed record TickRuleResponse(string Market, string From, string? To, string Tick);

/// <summary>GET /api/tick-sizes: the order ticket steps and checks prices with the same table the server enforces.</summary>
internal static class TickSizeEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/api/tick-sizes", async (ITickSizeSource source, CancellationToken cancellationToken) =>
        {
            var table = await source.GetAsync(cancellationToken);
            return TypedResults.Ok(table.Rules.Select(r => new TickRuleResponse(
                r.Market,
                Live.MarketFanout.Text(r.From)!,
                Live.MarketFanout.Text(r.To),
                Live.MarketFanout.Text(r.Tick)!)).ToList());
        }).RequireAuthorization();
}
