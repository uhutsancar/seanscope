using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using Terminal.Contracts.Market;
using Terminal.MarketWorker;
using Terminal.MarketWorker.Catalog;
using Terminal.MarketWorker.Synthetic;
using Xunit;

namespace Terminal.UnitTests;

public sealed class SyntheticTickerTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 27, 7, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task After_the_machine_sleeps_the_ticker_resumes_from_now_instead_of_replaying_the_gap()
    {
        var instrument = new AdapterInstrument(Guid.CreateVersion7(Start), Markets.Us, "AAPL", 231.18m);
        var ticks = new TickSizeTable([new TickRule(Markets.Us, 0m, null, 0.01m)]);
        var state = new MarketState();
        state.Publish(new SyntheticMarket(new CatalogSnapshot([instrument], ticks), seed: 42, alwaysOpen: true, new HashSet<string> { Markets.Us }));
        var time = new JumpingClock(Start);
        var ticker = new SyntheticTicker(state, time, Options.Create(new SyntheticOptions()), NullLogger<SyntheticTicker>.Instance);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(10));
        var streams = ticker.Start(stop.Token);

        await streams.Trades.ReadAsync(stop.Token);
        var asleep = time.GetUtcNow();
        var wake = time.Jump(TimeSpan.FromHours(6));
        var seen = new List<DateTimeOffset>();
        while (seen.Count == 0 || seen[^1] < wake)
        {
            seen.Add((await streams.Trades.ReadAsync(stop.Token)).ExchangeTime);
        }

        await stop.CancelAsync();

        // Replaying the gap would emit trades stamped inside the six hours of sleep; resuming skips straight to now.
        seen.ShouldAllBe(at => at <= asleep || at >= wake);
    }

    /// <summary>Runs in real time from a chosen start and can leap forward, like a laptop waking from sleep.</summary>
    private sealed class JumpingClock(DateTimeOffset start) : TimeProvider
    {
        private long offsetTicks = (start - System.GetUtcNow()).Ticks;

        public DateTimeOffset Jump(TimeSpan by)
        {
            Interlocked.Add(ref offsetTicks, by.Ticks);
            return GetUtcNow();
        }

        public override DateTimeOffset GetUtcNow() => System.GetUtcNow().AddTicks(Interlocked.Read(ref offsetTicks));
    }
}
