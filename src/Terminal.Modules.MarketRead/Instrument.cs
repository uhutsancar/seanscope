namespace Terminal.Modules.MarketRead;

internal sealed class Instrument
{
    public Guid Id { get; init; }
    public required string Code { get; init; }
    public required string Symbol { get; init; }
    public required string Market { get; init; }
    public required string Name { get; init; }
    public required string Currency { get; init; }

    /// <summary>Starting level for the synthetic feed; never shown as a market price.</summary>
    public decimal ReferencePrice { get; init; }

    // Accent- and case-folded copies used only for prefix search (see SearchKey).
    public required string SearchSymbol { get; init; }
    public required string SearchText { get; init; }
}

internal sealed class ProviderSymbol
{
    public Guid InstrumentId { get; init; }
    public required string Provider { get; init; }
    public required string Symbol { get; init; }
}

/// <summary>plan-00 §5: price ranges and their tick; a null upper bound means "and above".</summary>
internal sealed class TickSizeRule
{
    public required string Market { get; init; }
    public decimal PriceFrom { get; init; }
    public decimal? PriceTo { get; init; }
    public decimal Tick { get; init; }
}

/// <summary>A closed or still-open bar; key (instrument, feed, interval, bucket start). Written by the market worker.</summary>
internal sealed class Bar
{
    public Guid InstrumentId { get; init; }
    public required string Feed { get; init; }
    public required string Interval { get; init; }
    public DateTimeOffset BucketStart { get; init; }
    public decimal Open { get; init; }
    public decimal High { get; init; }
    public decimal Low { get; init; }
    public decimal Close { get; init; }
    public decimal Volume { get; init; }
    public int TradeCount { get; init; }
    public int Revision { get; init; }
    public required string Source { get; init; }
    public DateOnly SessionDate { get; init; }
    public bool IsFinal { get; init; }
    public long Seq { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}
