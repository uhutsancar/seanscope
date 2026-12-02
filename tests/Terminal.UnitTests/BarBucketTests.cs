using Shouldly;
using Terminal.Contracts.Market;
using Terminal.MarketWorker.Bars;
using Xunit;

namespace Terminal.UnitTests;

public sealed class BarBucketTests
{
    private static readonly MarketCalendar Us = MarketCalendar.For(Markets.Us, alwaysOpen: false);
    private static readonly MarketCalendar Bist = MarketCalendar.For(Markets.Bist, alwaysOpen: false);

    private static DateTimeOffset Utc(string value) => DateTimeOffset.Parse(value, null, System.Globalization.DateTimeStyles.AssumeUniversal);

    [Theory]
    [InlineData("1m", "2026-03-09T14:07:42Z", "2026-03-09T14:07:00Z")]
    [InlineData("5m", "2026-03-09T14:07:42Z", "2026-03-09T14:05:00Z")]
    [InlineData("15m", "2026-03-09T14:07:42Z", "2026-03-09T14:00:00Z")]
    [InlineData("1h", "2026-03-09T14:07:42Z", "2026-03-09T14:00:00Z")]
    public void Intraday_buckets_are_aligned_to_the_utc_clock(string interval, string trade, string start) =>
        BarBuckets.For(interval, Utc(trade), Us).Start.ShouldBe(Utc(start));

    [Fact]
    public void The_first_us_hourly_bar_covers_only_09_30_to_10_00()
    {
        var opening = Utc("2026-03-09T13:30:00Z");

        Us.IsOpen(opening.AddMinutes(-1)).ShouldBeFalse();
        Us.IsOpen(opening).ShouldBeTrue();
        var firstHour = BarBuckets.For(BarIntervals.OneHour, opening, Us);
        firstHour.Start.ShouldBe(Utc("2026-03-09T13:00:00Z"));
        firstHour.End.ShouldBe(Utc("2026-03-09T14:00:00Z"));
        BarBuckets.For(BarIntervals.OneHour, Utc("2026-03-09T14:00:00Z"), Us).Start.ShouldBe(firstHour.End);
    }

    [Theory]
    [InlineData("2026-03-06T15:00:00Z", "2026-03-06", "2026-03-06T14:30:00Z")]
    [InlineData("2026-03-09T15:00:00Z", "2026-03-09", "2026-03-09T13:30:00Z")]
    [InlineData("2026-10-30T15:00:00Z", "2026-10-30", "2026-10-30T13:30:00Z")]
    [InlineData("2026-11-02T15:00:00Z", "2026-11-02", "2026-11-02T14:30:00Z")]
    [InlineData("2026-03-10T03:00:00Z", "2026-03-09", "2026-03-09T13:30:00Z")]
    public void Us_daily_bars_follow_the_new_york_session_date_across_daylight_saving_changes(string trade, string session, string start)
    {
        var bucket = BarBuckets.For(BarIntervals.OneDay, Utc(trade), Us);

        bucket.SessionDate.ShouldBe(DateOnly.Parse(session, System.Globalization.CultureInfo.InvariantCulture));
        bucket.Start.ShouldBe(Utc(start));
        bucket.Start.Offset.ShouldBe(TimeSpan.Zero);
    }

    [Theory]
    [InlineData("2026-03-09T07:30:00Z", "2026-03-09", "2026-03-09T07:00:00Z")]
    [InlineData("2026-03-09T21:30:00Z", "2026-03-10", "2026-03-10T07:00:00Z")]
    public void Bist_daily_bars_follow_the_istanbul_session_date(string trade, string session, string start)
    {
        var bucket = BarBuckets.For(BarIntervals.OneDay, Utc(trade), Bist);

        bucket.SessionDate.ShouldBe(DateOnly.Parse(session, System.Globalization.CultureInfo.InvariantCulture));
        bucket.Start.ShouldBe(Utc(start));
    }

    [Fact]
    public void Sessions_are_closed_at_weekends_unless_always_open()
    {
        var saturday = Utc("2026-03-07T15:00:00Z");

        Us.IsOpen(saturday).ShouldBeFalse();
        MarketCalendar.For(Markets.Us, alwaysOpen: true).IsOpen(saturday).ShouldBeTrue();
    }

    [Theory]
    [InlineData("BIST", 19.996, 20.00)]
    [InlineData("BIST", 24.01, 24.02)]
    [InlineData("BIST", 312.87, 312.75)]
    [InlineData("BIST", 2601.2, 2600.0)]
    [InlineData("US", 231.184, 231.18)]
    [InlineData("US", 0.51237, 0.5124)]
    public void Synthetic_prices_snap_to_the_tick_table(string market, double price, double expected)
    {
        var ticks = new TickSizeTable(
        [
            new TickRule("BIST", 0.01m, 19.99m, 0.01m),
            new TickRule("BIST", 20m, 49.98m, 0.02m),
            new TickRule("BIST", 250m, 499.75m, 0.25m),
            new TickRule("BIST", 2500m, null, 2.50m),
            new TickRule("US", 0m, 0.9999m, 0.0001m),
            new TickRule("US", 1m, null, 0.01m),
        ]);

        ticks.Round(market, (decimal)price).ShouldBe((decimal)expected);
    }

    [Fact]
    public void Merging_closed_minutes_with_the_open_minute_keeps_first_open_and_last_close()
    {
        var closed = BarAccumulator.Restore(10m, 12m, 9m, 11m, 30m, 3, Utc("2026-03-09T14:00:00Z"), Utc("2026-03-09T14:01:59Z"));
        var open = new BarAccumulator();
        open.Apply(11.5m, 5m, Utc("2026-03-09T14:02:10Z"));
        open.Apply(13m, 5m, Utc("2026-03-09T14:02:40Z"));

        var merged = BarAccumulator.Merge(closed, open);

        (merged.Open, merged.High, merged.Low, merged.Close, merged.Volume, merged.TradeCount).ShouldBe((10m, 13m, 9m, 13m, 40m, 5));
    }
}
