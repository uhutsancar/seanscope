namespace Terminal.Contracts.Market;

public enum AdapterCapability
{
    SymbolCatalog,
    HistoricalBars,
    Snapshot,
    LiveTrades,
    LiveQuotes,
    LiveBars,
}

/// <summary>
/// Every provider adapter names its feed and answers which capabilities it has; a capability it does not support
/// is reported as unsupported rather than faked. Each capability is its own interface below.
/// </summary>
public interface IMarketDataAdapter
{
    string Provider { get; }
    string Feed { get; }
    bool Supports(AdapterCapability capability);
}

public sealed record AdapterInstrument(Guid InstrumentId, string Market, string Symbol, decimal ReferencePrice);

public sealed record CatalogSymbol(string Symbol, string Market, string Name);

public sealed record HistoricalBar(
    DateTimeOffset BucketStart,
    decimal Open,
    decimal High,
    decimal Low,
    decimal Close,
    decimal Volume,
    int TradeCount);

public interface ISymbolCatalogSource : IMarketDataAdapter
{
    IAsyncEnumerable<CatalogSymbol> ListSymbolsAsync(CancellationToken cancellationToken);
}

public interface IHistoricalBarSource : IMarketDataAdapter
{
    /// <summary>One-minute bars in [from, until), oldest first.</summary>
    IAsyncEnumerable<HistoricalBar> GetMinuteBarsAsync(
        AdapterInstrument instrument,
        DateTimeOffset from,
        DateTimeOffset until,
        CancellationToken cancellationToken);
}

public interface ISnapshotSource : IMarketDataAdapter
{
    Task<MarketEvent?> GetSnapshotAsync(AdapterInstrument instrument, CancellationToken cancellationToken);
}

public interface ILiveTradeSource : IMarketDataAdapter
{
    IAsyncEnumerable<MarketEvent> StreamTradesAsync(IReadOnlyList<AdapterInstrument> instruments, CancellationToken cancellationToken);
}

public interface ILiveQuoteSource : IMarketDataAdapter
{
    IAsyncEnumerable<MarketEvent> StreamQuotesAsync(IReadOnlyList<AdapterInstrument> instruments, CancellationToken cancellationToken);
}

public interface ILiveBarSource : IMarketDataAdapter
{
    IAsyncEnumerable<BarEvent> StreamBarsAsync(IReadOnlyList<AdapterInstrument> instruments, CancellationToken cancellationToken);
}
