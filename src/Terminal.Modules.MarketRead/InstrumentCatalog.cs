using Microsoft.EntityFrameworkCore;
using Terminal.Contracts.Market;

namespace Terminal.Modules.MarketRead;

internal sealed class InstrumentCatalog(MarketReadDb db) : IInstrumentCatalog
{
    public async Task<IReadOnlyList<InstrumentRef>> FindByIdsAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        return await db.Instruments.AsNoTracking()
            .Where(i => ids.Contains(i.Id))
            .Select(i => new InstrumentRef(i.Id, i.Code, i.Symbol, i.Market, i.Name, i.Currency))
            .ToListAsync(cancellationToken);
    }
}
