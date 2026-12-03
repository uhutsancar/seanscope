extern alias worker;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Terminal.Contracts.Market;
using Terminal.IntegrationTests.Infrastructure;
using Terminal.Modules.MarketRead;
using worker::Terminal.MarketWorker.Bars;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>
/// 5m, 15m, 1h and 1d bars are aggregated from stored one-minute bars by SQL. One US session
/// hour after the March DST change: 09:30–10:29 New York is 13:30–14:29 UTC; the first hourly bar holds 09:30–10:00.
/// </summary>
public sealed class DerivedBarTests(ApiFixture api)
{
    private const string Feed = "test-derived";
    private const int Minutes = 60;
    private static readonly DateTimeOffset SessionOpen = new(2026, 3, 10, 13, 30, 0, TimeSpan.Zero);
    private static readonly MarketCalendar Us = MarketCalendar.For(Markets.Us, alwaysOpen: false);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("5m", 0, 5)]
    [InlineData("15m", 0, 15)]
    [InlineData("1h", 0, 30)]
    [InlineData("1h", 30, 30)]
    [InlineData("1d", 0, 60)]
    public async Task Derived_bucket_aggregates_its_minutes(string interval, int firstMinute, int count)
    {
        var instrumentId = await UsInstrumentAsync();
        await using var dataSource = NpgsqlDataSource.Create(api.ConnectionString);
        var repository = new BarRepository(dataSource);
        var now = TimeProvider.System.GetUtcNow();
        var feed = $"{Feed}-{Guid.NewGuid():N}"[..32];
        await repository.UpsertMinuteBarsAsync(instrumentId, feed, MinuteBars(), now, Ct);

        var bucket = BarBuckets.For(interval, SessionOpen.AddMinutes(firstMinute), Us);
        var stored = await repository.RecomputeDerivedAsync(instrumentId, feed, interval, bucket, Us, now, Ct);

        stored.ShouldNotBeNull();
        // Intraday buckets sit on the UTC clock, so the first hourly bucket (13:00–14:00 UTC) holds only 09:30–10:00.
        stored.BucketStart.ShouldBe(interval == BarIntervals.OneDay ? Us.SessionOpen(bucket.SessionDate) : Floor(SessionOpen.AddMinutes(firstMinute), interval));
        var last = firstMinute + count - 1;
        stored.Open.ShouldBe(100m + firstMinute);
        stored.High.ShouldBe(100m + last + 2);
        stored.Low.ShouldBe(100m + firstMinute - 1);
        stored.Close.ShouldBe(100m + last + 1);
        stored.Volume.ShouldBe(Enumerable.Range(firstMinute, count).Sum(i => 10m + i));
        stored.TradeCount.ShouldBe(count);
    }

    [Fact]
    public async Task A_bucket_without_minutes_gets_no_row()
    {
        var instrumentId = await UsInstrumentAsync();
        await using var dataSource = NpgsqlDataSource.Create(api.ConnectionString);
        var repository = new BarRepository(dataSource);
        var bucket = BarBuckets.For(BarIntervals.FiveMinutes, SessionOpen.AddDays(-1), Us);

        var stored = await repository.RecomputeDerivedAsync(instrumentId, $"{Feed}-empty", BarIntervals.FiveMinutes, bucket, Us, TimeProvider.System.GetUtcNow(), Ct);

        stored.ShouldBeNull();
    }

    [Fact]
    public async Task A_daily_bar_holds_its_whole_session_date_and_nothing_else()
    {
        var instrumentId = await UsInstrumentAsync();
        await using var dataSource = NpgsqlDataSource.Create(api.ConnectionString);
        var repository = new BarRepository(dataSource);
        var now = TimeProvider.System.GetUtcNow();
        var feed = $"{Feed}-{Guid.NewGuid():N}"[..32];
        // Midnight New York starts 2026-03-10, so that minute counts though it is outside the session; the one before is 03-09's.
        var midnight = Us.DayStart(DateOnly.FromDateTime(SessionOpen.UtcDateTime));
        await repository.UpsertMinuteBarsAsync(instrumentId, feed, [Minute(midnight, 50m, 1), Minute(midnight.AddMinutes(-1), 999m, 2), .. MinuteBars()], now, Ct);

        var bucket = BarBuckets.For(BarIntervals.OneDay, SessionOpen, Us);
        var stored = await repository.RecomputeDerivedAsync(instrumentId, feed, BarIntervals.OneDay, bucket, Us, now, Ct);

        stored.ShouldNotBeNull();
        stored.Open.ShouldBe(50m);
        stored.High.ShouldBe(100m + Minutes + 1);
        stored.TradeCount.ShouldBe(Minutes + 1);
    }

    private static DateTimeOffset Floor(DateTimeOffset time, string interval) =>
        new(time.UtcTicks - (time.UtcTicks % BarBuckets.Length(interval).Ticks), TimeSpan.Zero);

    /// <summary>Minute i: open 100+i, high open+2, low open−1, close open+1, volume 10+i, one trade.</summary>
    private static List<(MinuteBar Bar, long Seq)> MinuteBars() =>
        Enumerable.Range(0, Minutes).Select(i => Minute(SessionOpen.AddMinutes(i), 100m + i, i + 1)).ToList();

    private static (MinuteBar Bar, long Seq) Minute(DateTimeOffset start, decimal open, int index)
    {
        var bucket = BarBuckets.For(BarIntervals.OneMinute, start, Us);
        var values = BarAccumulator.Restore(open, open + 2, open - 1, open + 1, 10m + index - 1, 1, bucket.Start, bucket.End);
        return (new MinuteBar(bucket, values, 0, true), index);
    }

    private async Task<Guid> UsInstrumentAsync()
    {
        await using var scope = api.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MarketReadDb>();
        return await db.Instruments.AsNoTracking().Where(i => i.Market == Markets.Us).Select(i => i.Id).FirstAsync(Ct);
    }
}
