namespace Terminal.MarketWorker.Synthetic;

/// <summary>Shared by the bootstrap (which builds the market), the feed and the health check.</summary>
internal sealed class MarketState
{
    private readonly TaskCompletionSource<SyntheticMarket> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long lastProducedTicks;

    public Task<SyntheticMarket> Ready => ready.Task;

    public DateTimeOffset? LastProducedAt
    {
        get
        {
            var ticks = Interlocked.Read(ref lastProducedTicks);
            return ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero);
        }
    }

    public void Publish(SyntheticMarket market) => ready.TrySetResult(market);

    public void MarkProduced(DateTimeOffset at) => Interlocked.Exchange(ref lastProducedTicks, at.UtcTicks);
}
