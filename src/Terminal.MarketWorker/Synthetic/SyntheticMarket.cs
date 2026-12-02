using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using Terminal.Contracts.Market;
using Terminal.MarketWorker.Catalog;

namespace Terminal.MarketWorker.Synthetic;

/// <summary>One instrument's simulated state: its own seeded generator, fixed volatility and trade rate, and price.</summary>
internal sealed class SimulatedInstrument
{
    private const double MinVolatility = 0.20;
    private const double VolatilitySpread = 0.40;
    private const double MinTradesPerSecond = 1;
    private const double TradesPerSecondSpread = 4;

    public SimulatedInstrument(AdapterInstrument instrument, MarketCalendar calendar, int seed)
    {
        Instrument = instrument;
        Calendar = calendar;
        Random = new Random(seed);
        AnnualVolatility = MinVolatility + (VolatilitySpread * Random.NextDouble());
        TradesPerSecond = MinTradesPerSecond + (TradesPerSecondSpread * Random.NextDouble());
        Price = instrument.ReferencePrice;
        Mid = (double)instrument.ReferencePrice;
    }

    public AdapterInstrument Instrument { get; }
    public MarketCalendar Calendar { get; }
    public Random Random { get; }
    public double AnnualVolatility { get; }
    public double TradesPerSecond { get; }
    /// <summary>The last published (tick-snapped) price.</summary>
    public decimal Price { get; private set; }

    /// <summary>
    /// The unrounded path. Snapping the path itself would pin it: a GBM step smaller than half a tick would round
    /// back to the same price forever, which with BIST's 0.25 ticks is most steps.
    /// </summary>
    public double Mid { get; private set; }

    public void Reset(decimal price)
    {
        Price = price;
        Mid = (double)price;
    }

    public void Move(double factor, decimal snapped)
    {
        Mid *= factor;
        Price = snapped;
    }
}

/// <summary>
/// The synthetic market (plan-03 §2): prices follow geometric Brownian motion and are snapped to the tick table;
/// every instrument draws from its own generator seeded by hash(Synthetic:Seed, instrumentId), so a run is reproducible.
/// </summary>
internal sealed class SyntheticMarket
{
    private const double SecondsPerYear = 365.25 * 24 * 3600;
    private const int MaxQuantity = 500;
    private const int MaxSpreadTicks = 3;

    private readonly Dictionary<Guid, SimulatedInstrument> instruments;
    private readonly TickSizeTable ticks;

    // Only markets whose provider is synthetic (plan-00 §12) are simulated; the others only lend their calendar.
    public SyntheticMarket(CatalogSnapshot catalog, int seed, bool alwaysOpen, IReadOnlySet<string> simulatedMarkets)
    {
        ticks = catalog.Ticks;
        instruments = catalog.Instruments.ToDictionary(
            instrument => instrument.InstrumentId,
            instrument => new SimulatedInstrument(
                instrument,
                MarketCalendar.For(instrument.Market, alwaysOpen && simulatedMarkets.Contains(instrument.Market)),
                SeedFor(seed, instrument.InstrumentId)));
        Simulated = instruments.Values.Where(i => simulatedMarkets.Contains(i.Instrument.Market)).ToList();
    }

    /// <summary>Every catalogue instrument, so bars and quotes of real feeds find their calendar.</summary>
    public IReadOnlyCollection<SimulatedInstrument> Instruments => instruments.Values;

    /// <summary>The instruments the synthetic feed produces for.</summary>
    public IReadOnlyList<SimulatedInstrument> Simulated { get; }

    public SimulatedInstrument this[Guid instrumentId] => instruments[instrumentId];

    public bool TryGet(Guid instrumentId, [MaybeNullWhen(false)] out SimulatedInstrument instrument) =>
        instruments.TryGetValue(instrumentId, out instrument);

    /// <summary>Stable across processes and machines (unlike HashCode), so the same seed replays the same paths.</summary>
    public static int SeedFor(int seed, Guid instrumentId)
    {
        Span<byte> bytes = stackalloc byte[16];
        instrumentId.TryWriteBytes(bytes);
        var hash = (uint)seed * 2654435761u;
        for (var i = 0; i < bytes.Length; i += 4)
        {
            hash = (hash ^ BinaryPrimitives.ReadUInt32LittleEndian(bytes[i..])) * 16777619u;
        }

        return (int)(hash & int.MaxValue);
    }

    /// <summary>Advances the price by a GBM step of the given length and returns it snapped to the tick table.</summary>
    public decimal Step(SimulatedInstrument instrument, double seconds)
    {
        var years = Math.Max(seconds, 0) / SecondsPerYear;
        var sigma = instrument.AnnualVolatility;
        var shock = NextGaussian(instrument.Random) * sigma * Math.Sqrt(years);
        var factor = Math.Exp((-0.5 * sigma * sigma * years) + shock);
        instrument.Move(factor, ticks.Round(instrument.Instrument.Market, (decimal)(instrument.Mid * factor)));
        return instrument.Price;
    }

    public static decimal Quantity(SimulatedInstrument instrument) =>
        1 + (int)(Math.Pow(instrument.Random.NextDouble(), 3) * (MaxQuantity - 1));

    /// <summary>Bid and ask around a price, 1–3 ticks apart, with sizes of 1–500.</summary>
    public (decimal Bid, decimal BidSize, decimal Ask, decimal AskSize) Quote(SimulatedInstrument instrument, decimal price)
    {
        var tick = ticks.TickFor(instrument.Instrument.Market, price);
        var spread = instrument.Random.Next(1, MaxSpreadTicks + 1) * tick;
        var bid = ticks.Round(instrument.Instrument.Market, price - (spread / 2));
        return (bid, instrument.Random.Next(1, MaxQuantity + 1), bid + spread, instrument.Random.Next(1, MaxQuantity + 1));
    }

    /// <summary>Seconds to the next trade of a Poisson process with the instrument's rate.</summary>
    public static double NextTradeGap(SimulatedInstrument instrument) =>
        -Math.Log(1 - instrument.Random.NextDouble()) / instrument.TradesPerSecond;

    private static double NextGaussian(Random random)
    {
        var u1 = 1.0 - random.NextDouble();
        var u2 = random.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }
}
