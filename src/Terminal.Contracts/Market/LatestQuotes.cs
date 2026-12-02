namespace Terminal.Contracts.Market;

public sealed record LatestQuote(Guid InstrumentId, string Feed, decimal Bid, decimal Ask, DateTimeOffset AsOf);

/// <summary>The newest quote the market cache holds for an instrument, or null when there is none.</summary>
public interface ILatestQuoteSource
{
    Task<LatestQuote?> GetAsync(Guid instrumentId, CancellationToken cancellationToken);
}
