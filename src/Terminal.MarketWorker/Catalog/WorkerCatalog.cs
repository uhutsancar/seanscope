using Npgsql;
using Terminal.Contracts.Market;

namespace Terminal.MarketWorker.Catalog;

internal sealed record CatalogSnapshot(IReadOnlyList<AdapterInstrument> Instruments, TickSizeTable Ticks);

/// <summary>The worker's read of the market catalogue (owned by the MarketRead module's schema).</summary>
internal sealed class WorkerCatalog(NpgsqlDataSource dataSource)
{
    public async Task<CatalogSnapshot> LoadAsync(CancellationToken cancellationToken)
    {
        var instruments = new List<AdapterInstrument>();
        await using (var command = dataSource.CreateCommand(
            "SELECT id, market, symbol, reference_price FROM market.instruments ORDER BY market, symbol"))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                instruments.Add(new AdapterInstrument(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetDecimal(3)));
            }
        }

        var rules = new List<TickRule>();
        await using (var command = dataSource.CreateCommand(
            "SELECT market, price_from, price_to, tick FROM market.tick_size_rules ORDER BY market, price_from"))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                rules.Add(new TickRule(
                    reader.GetString(0),
                    reader.GetDecimal(1),
                    reader.IsDBNull(2) ? null : reader.GetDecimal(2),
                    reader.GetDecimal(3)));
            }
        }

        if (instruments.Count == 0 || rules.Count == 0)
        {
            throw new InvalidOperationException("The market catalogue is empty; run `dotnet run --project src/Terminal.Api -- seed` first.");
        }

        return new CatalogSnapshot(instruments, new TickSizeTable(rules));
    }

    /// <summary>The provider's own symbols mapped to catalogue instruments (market.provider_symbols).</summary>
    public async Task<IReadOnlyDictionary<string, AdapterInstrument>> ProviderSymbolsAsync(string provider, CancellationToken cancellationToken)
    {
        var symbols = new Dictionary<string, AdapterInstrument>(StringComparer.Ordinal);
        await using var command = dataSource.CreateCommand("""
            SELECT p.symbol, i.id, i.market, i.symbol, i.reference_price
            FROM market.provider_symbols p JOIN market.instruments i ON i.id = p.instrument_id
            WHERE p.provider = $1
            """);
        command.Parameters.Add(new() { Value = provider });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            symbols[reader.GetString(0)] = new AdapterInstrument(reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetDecimal(4));
        }

        return symbols;
    }
}
