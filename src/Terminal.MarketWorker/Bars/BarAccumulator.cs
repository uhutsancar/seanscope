namespace Terminal.MarketWorker.Bars;

/// <summary>
/// OHLCV of the trades applied so far. Open and close follow exchange time, not arrival order, so an out-of-order
/// trade still lands in the right place: open is the earliest trade, close the latest.
/// </summary>
internal sealed class BarAccumulator
{
    public decimal Open { get; private set; }
    public decimal High { get; private set; }
    public decimal Low { get; private set; }
    public decimal Close { get; private set; }
    public decimal Volume { get; private set; }
    public int TradeCount { get; private set; }
    public DateTimeOffset FirstTime { get; private set; }
    public DateTimeOffset LastTime { get; private set; }

    public void Apply(decimal price, decimal quantity, DateTimeOffset time)
    {
        if (TradeCount == 0)
        {
            Open = High = Low = Close = price;
            FirstTime = LastTime = time;
        }
        else
        {
            if (time < FirstTime)
            {
                Open = price;
                FirstTime = time;
            }

            if (time >= LastTime)
            {
                Close = price;
                LastTime = time;
            }

            High = Math.Max(High, price);
            Low = Math.Min(Low, price);
        }

        Volume += quantity;
        TradeCount++;
    }

    public BarAccumulator Copy() => (BarAccumulator)MemberwiseClone();

    /// <summary>Combines two partial bars of one bucket (closed minutes plus the open minute) by time order.</summary>
    public static BarAccumulator Merge(BarAccumulator earlier, BarAccumulator later)
    {
        if (earlier.TradeCount == 0)
        {
            return later.Copy();
        }

        if (later.TradeCount == 0)
        {
            return earlier.Copy();
        }

        return Restore(
            earlier.FirstTime <= later.FirstTime ? earlier.Open : later.Open,
            Math.Max(earlier.High, later.High),
            Math.Min(earlier.Low, later.Low),
            later.LastTime >= earlier.LastTime ? later.Close : earlier.Close,
            earlier.Volume + later.Volume,
            earlier.TradeCount + later.TradeCount,
            earlier.FirstTime <= later.FirstTime ? earlier.FirstTime : later.FirstTime,
            later.LastTime >= earlier.LastTime ? later.LastTime : earlier.LastTime);
    }

    /// <summary>Rebuilds a persisted accumulator (Redis recovery state).</summary>
    public static BarAccumulator Restore(
        decimal open,
        decimal high,
        decimal low,
        decimal close,
        decimal volume,
        int tradeCount,
        DateTimeOffset firstTime,
        DateTimeOffset lastTime) => new()
    {
        Open = open,
        High = high,
        Low = low,
        Close = close,
        Volume = volume,
        TradeCount = tradeCount,
        FirstTime = firstTime,
        LastTime = lastTime,
    };
}
