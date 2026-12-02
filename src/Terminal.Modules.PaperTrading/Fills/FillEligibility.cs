using Terminal.Contracts.Market;

namespace Terminal.Modules.PaperTrading.Fills;

/// <summary>
/// plan-00 §8: a quote may price a fill only when it is at most five seconds old and comes from a live feed.
/// The apinoktam snapshot feed is sampled, not a quote stream, and never fills. The session is checked by the caller.
/// </summary>
internal static class FillEligibility
{
    public static readonly TimeSpan MaxQuoteAge = TimeSpan.FromSeconds(5);

    public static bool IsLiveFeed(string feed) => feed is Feeds.Synthetic or Feeds.AlpacaIex;

    public static bool IsFresh(DateTimeOffset asOf, DateTimeOffset now) => now - asOf <= MaxQuoteAge;

    public static bool IsUsable(MarketEvent quote, DateTimeOffset now) =>
        quote.EventType == MarketEventType.Quote
        && IsLiveFeed(quote.Feed)
        && quote.Bid is > 0
        && quote.Ask is > 0
        && IsFresh(quote.ExchangeTime, now);
}
