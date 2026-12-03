using Terminal.Contracts.Market;
using Terminal.MarketWorker.Kafka;

namespace Terminal.MarketWorker.Quotes;

/// <summary>
/// Keeps the newest raw quote per instrument until the next drain. An instrument that got no quote since the last
/// drain is not returned, so an unchanged instrument publishes nothing.
/// </summary>
internal sealed class QuoteConflator
{
    private readonly Lock gate = new();
    private Dictionary<Guid, MarketEvent> pending = [];

    public void Offer(MarketEvent quote)
    {
        lock (gate)
        {
            // An older sequence arriving late never replaces a newer quote: the live stream must not step backwards.
            if (!pending.TryGetValue(quote.InstrumentId, out var known) || known.ProviderSequence <= quote.ProviderSequence)
            {
                pending[quote.InstrumentId] = quote;
            }
        }
    }

    public IReadOnlyCollection<MarketEvent> Drain()
    {
        lock (gate)
        {
            if (pending.Count == 0)
            {
                return [];
            }

            var taken = pending;
            pending = [];
            return taken.Values;
        }
    }
}

/// <summary>
/// Every 250 ms the latest quote of each instrument that changed goes to market.quotes.live.v1, unchanged: the original
/// event id, provider sequence, exchange time and receive time travel on, so latency metrics and the clients' sequence
/// checks see the quote as the provider sent it. Doing this once here spares every API instance the raw stream.
/// </summary>
internal sealed class LiveQuotePublisher(QuoteConflator conflator, MarketProducer producer, TimeProvider time) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(250);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            foreach (var quote in conflator.Drain())
            {
                producer.EnqueueLiveQuote(quote);
            }
        }
    }
}
