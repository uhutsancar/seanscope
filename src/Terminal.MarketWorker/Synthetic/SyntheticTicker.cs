using System.Threading.Channels;
using Microsoft.Extensions.Options;
using Terminal.Contracts.Market;

namespace Terminal.MarketWorker.Synthetic;

internal sealed record TickerStreams(ChannelReader<MarketEvent> Trades, ChannelReader<MarketEvent> Quotes);

/// <summary>
/// Drives the live synthetic market: each instrument trades as a Poisson process at its own rate, every trade moves
/// the price by a GBM step and is followed by a fresh quote. Nothing is produced while a market is closed.
/// </summary>
internal sealed partial class SyntheticTicker(
    MarketState state,
    TimeProvider time,
    IOptions<SyntheticOptions> options,
    ILogger<SyntheticTicker> logger)
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan LateShift = TimeSpan.FromSeconds(75);

    /// <summary>
    /// How far behind schedule the ticker may fall and still emit every missed trade. Past it (the process was
    /// paused or the machine slept) the price jumps over the gap in one step and trading resumes from now, rather
    /// than replaying hours of trades in a burst.
    /// </summary>
    private static readonly TimeSpan MaxCatchUp = TimeSpan.FromSeconds(5);
    private const int ChannelCapacity = 20_000;

    private readonly Lock gate = new();
    private TickerStreams? streams;

    public TickerStreams Start(CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (streams is not null)
            {
                return streams;
            }

            var channelOptions = new BoundedChannelOptions(ChannelCapacity) { FullMode = BoundedChannelFullMode.Wait, SingleWriter = true };
            var trades = Channel.CreateBounded<MarketEvent>(channelOptions);
            var quotes = Channel.CreateBounded<MarketEvent>(channelOptions);
            streams = new TickerStreams(trades.Reader, quotes.Reader);
            _ = RunAsync(trades.Writer, quotes.Writer, cancellationToken);
            return streams;
        }
    }

    private async Task RunAsync(ChannelWriter<MarketEvent> trades, ChannelWriter<MarketEvent> quotes, CancellationToken cancellationToken)
    {
        Exception? failure = null;
        try
        {
            var market = await state.Ready.WaitAsync(cancellationToken);
            var run = new TickerRun(market, options.Value, time.GetUtcNow());
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TickInterval, cancellationToken);
                await EmitDueAsync(run, trades, quotes, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            LogStopped(logger);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Completing the channels with the failure hands it to the feed service, which stops the host.
            failure = exception;
        }
        finally
        {
            trades.TryComplete(failure);
            quotes.TryComplete(failure);
        }
    }

    private async Task EmitDueAsync(TickerRun run, ChannelWriter<MarketEvent> trades, ChannelWriter<MarketEvent> quotes, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        foreach (var instrument in run.Market.Simulated)
        {
            if (!instrument.Calendar.IsOpen(now))
            {
                run.Skip(instrument, now);
                continue;
            }

            if (now - run.NextTradeAt(instrument) > MaxCatchUp)
            {
                run.Resume(instrument, now);
            }

            while (run.NextTradeAt(instrument) <= now)
            {
                var (trade, quote) = run.Trade(instrument, now);
                foreach (var outgoing in run.WithFaults(trade, now))
                {
                    await trades.WriteAsync(outgoing, cancellationToken);
                }

                await quotes.WriteAsync(quote, cancellationToken);
                state.MarkProduced(now);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "synthetic ticker stopped")]
    private static partial void LogStopped(ILogger logger);

    /// <summary>One live run: per-instrument schedules, a run id so trade ids never repeat across restarts.</summary>
    private sealed class TickerRun(SyntheticMarket market, SyntheticOptions options, DateTimeOffset start)
    {
        private readonly string runId = Guid.CreateVersion7(start).ToString("N")[^8..];
        private readonly Dictionary<Guid, DateTimeOffset> next = market.Simulated.ToDictionary(
            i => i.Instrument.InstrumentId, i => start.AddSeconds(SyntheticMarket.NextTradeGap(i)));
        private readonly Dictionary<Guid, DateTimeOffset> last = market.Simulated.ToDictionary(i => i.Instrument.InstrumentId, _ => start);
        private readonly Random faults = new(options.Seed);
        private MarketEvent? held;

        // Microseconds since the epoch at start: provider sequences keep rising across worker restarts.
        private long sequence = start.ToUnixTimeMilliseconds() * 1000;

        public SyntheticMarket Market { get; } = market;

        public DateTimeOffset NextTradeAt(SimulatedInstrument instrument) => next[instrument.Instrument.InstrumentId];

        public void Skip(SimulatedInstrument instrument, DateTimeOffset now)
        {
            next[instrument.Instrument.InstrumentId] = now.AddSeconds(SyntheticMarket.NextTradeGap(instrument));
            last[instrument.Instrument.InstrumentId] = now;
        }

        public void Resume(SimulatedInstrument instrument, DateTimeOffset now)
        {
            var id = instrument.Instrument.InstrumentId;
            Market.Step(instrument, (now - last[id]).TotalSeconds);
            Skip(instrument, now);
        }

        public (MarketEvent Trade, MarketEvent Quote) Trade(SimulatedInstrument instrument, DateTimeOffset now)
        {
            var id = instrument.Instrument.InstrumentId;
            var at = next[id];
            var price = Market.Step(instrument, (at - last[id]).TotalSeconds);
            last[id] = at;
            next[id] = at.AddSeconds(SyntheticMarket.NextTradeGap(instrument));
            var tradeSeq = ++sequence;
            var trade = Event(MarketEventType.Trade, id, at, now, tradeSeq) with
            {
                ProviderTradeId = $"{runId}-{tradeSeq}",
                Price = price,
                Quantity = SyntheticMarket.Quantity(instrument),
            };
            var (bid, bidSize, ask, askSize) = Market.Quote(instrument, price);
            var quote = Event(MarketEventType.Quote, id, at, now, ++sequence) with
            {
                Price = price,
                Bid = bid,
                BidSize = bidSize,
                Ask = ask,
                AskSize = askSize,
            };
            return (trade, quote);
        }

        /// <summary>Test mode: re-sends, swaps or back-dates a share of trades (all rates are zero by default).</summary>
        public IEnumerable<MarketEvent> WithFaults(MarketEvent trade, DateTimeOffset now)
        {
            if (faults.NextDouble() < options.LateRate)
            {
                trade = trade with { ExchangeTime = now - LateShift };
            }

            if (held is not null)
            {
                yield return trade;
                yield return held;
                held = null;
                yield break;
            }

            if (faults.NextDouble() < options.OutOfOrderRate)
            {
                held = trade;
                yield break;
            }

            yield return trade;
            if (faults.NextDouble() < options.DuplicateRate)
            {
                yield return trade;
            }
        }

        private static MarketEvent Event(MarketEventType type, Guid instrumentId, DateTimeOffset at, DateTimeOffset now, long seq)
        {
            var eventId = Guid.CreateVersion7(now);
            return new MarketEvent
            {
                EventId = eventId,
                EventType = type,
                InstrumentId = instrumentId,
                Source = "synthetic",
                Feed = Feeds.Synthetic,
                ExchangeTime = at,
                ReceivedAt = now,
                ProviderSequence = seq,
                CorrelationId = eventId,
            };
        }
    }
}
