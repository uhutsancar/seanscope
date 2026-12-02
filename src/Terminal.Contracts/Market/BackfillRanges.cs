namespace Terminal.Contracts.Market;

/// <summary>plan-05 §4 history strategy, shared by the API (estimates, the user's button) and the worker (coverage).</summary>
public static class BackfillRanges
{
    public const int MinuteTradingDays = 5;
    public const int DailyYears = 2;

    /// <summary>Alpaca:MaxPagesPerBackfill default: one backfill never costs more than this many requests.</summary>
    public const int DefaultMaxPages = 5;

    /// <summary>Bars per page (the request's limit=10000).</summary>
    public const int BarsPerPage = 10_000;

    /// <summary>An upper estimate of the requests [from, to) costs for one symbol: one page per 10 000 bars.</summary>
    public static int EstimateRequests(string interval, DateTimeOffset from, DateTimeOffset to)
    {
        var span = to - from;
        var bars = SourceInterval(interval) == BarIntervals.OneDay ? span.TotalDays : span.TotalMinutes;
        return Math.Clamp((int)Math.Ceiling(bars / BarsPerPage), 1, DefaultMaxPages);
    }

    /// <summary>The 1m or 1d range a "load missing history" request covers; 5m, 15m and 1h load their 1m source.</summary>
    public static string SourceInterval(string interval) => interval == BarIntervals.OneDay ? BarIntervals.OneDay : BarIntervals.OneMinute;

    public static (DateTimeOffset From, DateTimeOffset To) Default(string interval, DateTimeOffset now, MarketCalendar calendar)
    {
        var to = new DateTimeOffset(now.UtcTicks - (now.UtcTicks % TimeSpan.TicksPerMinute), TimeSpan.Zero);
        if (SourceInterval(interval) == BarIntervals.OneDay)
        {
            return (to.AddYears(-DailyYears), to);
        }

        var day = calendar.SessionDate(now);
        var counted = 0;
        while (true)
        {
            if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && ++counted == MinuteTradingDays)
            {
                return (calendar.SessionOpen(day), to);
            }

            day = day.AddDays(-1);
        }
    }

    /// <summary>
    /// The smallest single range that holds every part of [from, to) not yet covered, or null when all of it is.
    /// One request range keeps the request count down; a covered gap inside it is fetched again, never counted twice.
    /// </summary>
    public static (DateTimeOffset From, DateTimeOffset To)? UncoveredHull(
        IEnumerable<(DateTimeOffset From, DateTimeOffset To)> covered,
        DateTimeOffset from,
        DateTimeOffset to)
    {
        var ranges = covered.ToList();
        var start = from;
        foreach (var range in ranges.OrderBy(r => r.From))
        {
            if (range.From <= start && range.To > start)
            {
                start = range.To;
            }
        }

        if (start >= to)
        {
            return null;
        }

        var end = to;
        foreach (var range in ranges.OrderByDescending(r => r.To))
        {
            if (range.To >= end && range.From < end)
            {
                end = range.From;
            }
        }

        return (start, end);
    }
}
