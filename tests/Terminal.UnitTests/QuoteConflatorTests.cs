using Shouldly;
using Terminal.Contracts.Market;
using Terminal.MarketWorker.Quotes;
using Xunit;

namespace Terminal.UnitTests;

public sealed class QuoteConflatorTests
{
    private static readonly Guid Busy = Guid.NewGuid();
    private static readonly Guid Quiet = Guid.NewGuid();

    [Fact]
    public void Only_the_last_quote_of_a_window_is_published_and_a_quiet_instrument_publishes_nothing()
    {
        var conflator = new QuoteConflator();
        conflator.Offer(Quote(Quiet, 1, 50m));
        conflator.Drain().Count.ShouldBe(1);

        conflator.Offer(Quote(Busy, 10, 100m));
        conflator.Offer(Quote(Busy, 11, 101m));
        conflator.Offer(Quote(Busy, 12, 102m));
        var drained = conflator.Drain();

        drained.ShouldHaveSingleItem().ProviderSequence.ShouldBe(12);
        drained.Single().Price.ShouldBe(102m);
        conflator.Drain().ShouldBeEmpty();
    }

    [Fact]
    public void A_late_older_quote_never_replaces_a_newer_one()
    {
        var conflator = new QuoteConflator();
        conflator.Offer(Quote(Busy, 20, 100m));
        conflator.Offer(Quote(Busy, 19, 99m));

        conflator.Drain().ShouldHaveSingleItem().ProviderSequence.ShouldBe(20);
    }

    private static MarketEvent Quote(Guid instrumentId, long sequence, decimal price)
    {
        var now = DateTimeOffset.UnixEpoch.AddSeconds(sequence);
        var eventId = Guid.CreateVersion7(now);
        return new MarketEvent
        {
            EventId = eventId,
            EventType = MarketEventType.Quote,
            InstrumentId = instrumentId,
            Source = "test",
            Feed = Feeds.Synthetic,
            ExchangeTime = now,
            ReceivedAt = now,
            ProviderSequence = sequence,
            Price = price,
            Bid = price,
            Ask = price,
            CorrelationId = eventId,
        };
    }
}
