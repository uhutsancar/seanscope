using System.Runtime.CompilerServices;
using Terminal.Contracts.Market;

namespace Terminal.MarketWorker.Synthetic;

/// <summary>
/// The synthetic provider: history and live trades/quotes come from the same simulated price paths, so the live feed
/// continues where the backfilled history ends. Snapshots, a symbol catalogue and provider bars are not supported.
/// </summary>
internal sealed class SyntheticAdapter(MarketState state, SyntheticTicker ticker) : IHistoricalBarSource, ILiveTradeSource, ILiveQuoteSource
{
    private const int StepsPerMinute = 6;
    private const double SecondsPerStep = 60.0 / StepsPerMinute;
    private const double MeanQuantity = 125.75;
    private const double VolumeJitter = 0.3;

    public string Provider => "synthetic";

    public string Feed => Feeds.Synthetic;

    public bool Supports(AdapterCapability capability) =>
        capability is AdapterCapability.HistoricalBars or AdapterCapability.LiveTrades or AdapterCapability.LiveQuotes;

    public async IAsyncEnumerable<HistoricalBar> GetMinuteBarsAsync(
        AdapterInstrument instrument,
        DateTimeOffset from,
        DateTimeOffset until,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var market = await state.Ready.WaitAsync(cancellationToken);
        var simulated = market[instrument.InstrumentId];
        for (var minute = from; minute < until; minute = minute.AddMinutes(1))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!simulated.Calendar.IsOpen(minute))
            {
                continue;
            }

            var open = simulated.Price;
            var (high, low) = (open, open);
            for (var step = 0; step < StepsPerMinute; step++)
            {
                var price = market.Step(simulated, SecondsPerStep);
                (high, low) = (Math.Max(high, price), Math.Min(low, price));
            }

            var expected = simulated.TradesPerSecond * 60;
            var trades = Math.Max(1, (int)Math.Round(expected + (Math.Sqrt(expected) * ((simulated.Random.NextDouble() * 2) - 1))));
            var volume = Math.Round(trades * MeanQuantity * (1 + (VolumeJitter * ((simulated.Random.NextDouble() * 2) - 1))));
            yield return new HistoricalBar(minute, open, high, low, simulated.Price, (decimal)volume, trades);
        }
    }

    public IAsyncEnumerable<MarketEvent> StreamTradesAsync(IReadOnlyList<AdapterInstrument> instruments, CancellationToken cancellationToken) =>
        ticker.Start(cancellationToken).Trades.ReadAllAsync(cancellationToken);

    public IAsyncEnumerable<MarketEvent> StreamQuotesAsync(IReadOnlyList<AdapterInstrument> instruments, CancellationToken cancellationToken) =>
        ticker.Start(cancellationToken).Quotes.ReadAllAsync(cancellationToken);
}
