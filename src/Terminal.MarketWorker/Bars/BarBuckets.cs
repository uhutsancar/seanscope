using Terminal.Contracts.Market;

namespace Terminal.MarketWorker.Bars;

internal readonly record struct Bucket(DateTimeOffset Start, DateTimeOffset End, DateOnly SessionDate);

/// <summary>
/// Intraday buckets are aligned to the UTC clock, as Alpaca aligns its bars; both markets sit on whole-hour offsets,
/// so the US first hourly bar covers only 09:30–10:00. Daily buckets follow the market's local session date.
/// </summary>
internal static class BarBuckets
{
    public static readonly IReadOnlyList<string> Derived =
        [BarIntervals.FiveMinutes, BarIntervals.FifteenMinutes, BarIntervals.OneHour, BarIntervals.OneDay];

    private static readonly IReadOnlyList<string> IntradayDerived =
        [BarIntervals.FiveMinutes, BarIntervals.FifteenMinutes, BarIntervals.OneHour];

    /// <summary>plan-00 §7: Alpaca's daily bar comes from the provider (1Day, `d`), never from its minutes.</summary>
    public static IReadOnlyList<string> DerivedFor(string feed) => feed == Feeds.AlpacaIex ? IntradayDerived : Derived;

    public static Bucket For(string interval, DateTimeOffset time, MarketCalendar calendar)
    {
        var sessionDate = calendar.SessionDate(time);
        if (interval == BarIntervals.OneDay)
        {
            return new Bucket(calendar.SessionOpen(sessionDate), calendar.SessionEnd(sessionDate), sessionDate);
        }

        var length = Length(interval);
        var utc = time.ToUniversalTime();
        var start = new DateTimeOffset(utc.Ticks - (utc.Ticks % length.Ticks), TimeSpan.Zero);
        return new Bucket(start, start + length, sessionDate);
    }

    public static TimeSpan Length(string interval) => interval switch
    {
        BarIntervals.OneMinute => TimeSpan.FromMinutes(1),
        BarIntervals.FiveMinutes => TimeSpan.FromMinutes(5),
        BarIntervals.FifteenMinutes => TimeSpan.FromMinutes(15),
        BarIntervals.OneHour => TimeSpan.FromHours(1),
        _ => throw new ArgumentOutOfRangeException(nameof(interval), interval, "Only intraday intervals have a fixed length."),
    };
}
