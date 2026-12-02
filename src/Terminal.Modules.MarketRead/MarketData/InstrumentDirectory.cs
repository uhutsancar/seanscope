using System.Collections.Frozen;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Terminal.Contracts.Market;

namespace Terminal.Modules.MarketRead.MarketData;

/// <summary>
/// The catalogue held in memory (40 rows, rarely changing) so hub subscriptions and quote lookups never query the
/// database per call. Refreshed every few minutes.
/// </summary>
internal sealed class InstrumentDirectory(IServiceScopeFactory scopes, TimeProvider time) : IDisposable
{
    private static readonly TimeSpan RefreshAfter = TimeSpan.FromMinutes(5);
    private readonly SemaphoreSlim gate = new(1, 1);
    private FrozenDictionary<Guid, InstrumentRef>? instruments;
    private DateTimeOffset loadedAt;

    public async ValueTask<FrozenDictionary<Guid, InstrumentRef>> GetAsync(CancellationToken cancellationToken)
    {
        if (instruments is { } cached && time.GetUtcNow() - loadedAt < RefreshAfter)
        {
            return cached;
        }

        await gate.WaitAsync(cancellationToken);
        try
        {
            if (instruments is null || time.GetUtcNow() - loadedAt >= RefreshAfter)
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<MarketReadDb>();
                var rows = await db.Instruments.AsNoTracking()
                    .Select(i => new InstrumentRef(i.Id, i.Code, i.Symbol, i.Market, i.Name, i.Currency))
                    .ToListAsync(cancellationToken);
                instruments = rows.ToFrozenDictionary(i => i.Id);
                loadedAt = time.GetUtcNow();
            }

            return instruments;
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose() => gate.Dispose();
}
