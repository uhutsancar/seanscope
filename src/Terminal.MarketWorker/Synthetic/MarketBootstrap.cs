using Microsoft.Extensions.Options;
using Terminal.Contracts.Market;
using Terminal.MarketWorker.Bars;
using Terminal.Hosting;
using Terminal.MarketWorker.Catalog;

namespace Terminal.MarketWorker.Synthetic;

/// <summary>
/// Runs before every other service: builds the synthetic market from the catalogue and, for an instrument with no
/// stored bars, writes BackfillDays of one-minute history plus its derived intervals. Live prices then continue from
/// the last stored close, so history and the live feed join without a jump.
/// </summary>
internal sealed partial class MarketBootstrap(
    WorkerCatalog catalog,
    BarRepository repository,
    IHistoricalBarSource history,
    MarketState state,
    IOptions<SyntheticOptions> options,
    IOptions<MarketModeOptions> mode,
    TimeProvider time,
    ILogger<MarketBootstrap> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var snapshot = await catalog.LoadAsync(cancellationToken);
        var simulated = new[] { Markets.Bist, Markets.Us }.Where(m => mode.Value.ProviderFor(m) == ProviderNames.Synthetic).ToHashSet();
        var market = new SyntheticMarket(snapshot, options.Value.Seed, options.Value.AlwaysOpen, simulated);
        state.Publish(market);
        var now = time.GetUtcNow();
        var until = new DateTimeOffset(now.UtcTicks - (now.UtcTicks % TimeSpan.TicksPerMinute), TimeSpan.Zero);
        foreach (var instrument in market.Simulated)
        {
            var lastClose = await repository.LastMinuteCloseAsync(instrument.Instrument.InstrumentId, Feeds.Synthetic, cancellationToken);
            if (lastClose is { } close)
            {
                instrument.Reset(close);
            }
            else if (options.Value.BackfillDays > 0)
            {
                await BackfillAsync(instrument, until, now, cancellationToken);
            }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task BackfillAsync(SimulatedInstrument instrument, DateTimeOffset until, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var from = until.AddDays(-options.Value.BackfillDays);
        var bars = new List<HistoricalBar>();
        await foreach (var bar in history.GetMinuteBarsAsync(instrument.Instrument, from, until, cancellationToken))
        {
            bars.Add(bar);
        }

        var id = instrument.Instrument.InstrumentId;
        await repository.CopyHistoryAsync(id, Feeds.Synthetic, instrument.Calendar, bars, now, cancellationToken);
        await repository.RebuildDerivedAsync(id, Feeds.Synthetic, instrument.Calendar, until, now, cancellationToken);
        LogBackfilled(logger, instrument.Instrument.Symbol, bars.Count);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "backfilled {Symbol}: {Count} one-minute bars")]
    private static partial void LogBackfilled(ILogger logger, string symbol, int count);
}
