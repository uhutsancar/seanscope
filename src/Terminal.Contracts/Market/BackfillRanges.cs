namespace Terminal.Contracts.Market;

/// <summary>History strategy, shared by the API (estimates, the user's button) and the worker (coverage).</summary>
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

    /// <summary>The smallest single range that holds every part of [from, to) not yet covered, or null when all of it is.</summary>
    public static (DateTimeOffset From, DateTimeOffset To)? UncoveredHull(
        IEnumerable<(DateTimeOffset From, DateTimeOffset To)> covered,
        DateTimeOffset from,
        DateTimeOffset to)
    {
        var gaps = Uncovered(covered, from, to);
        return gaps.Count == 0 ? null : (gaps[0].From, gaps[^1].To);
    }

    /// <summary>Every part of [from, to) the covered ranges leave open, oldest first; covered ranges may overlap.</summary>
    public static IReadOnlyList<(DateTimeOffset From, DateTimeOffset To)> Uncovered(
        IEnumerable<(DateTimeOffset From, DateTimeOffset To)> covered,
        DateTimeOffset from,
        DateTimeOffset to)
    {
        var gaps = new List<(DateTimeOffset From, DateTimeOffset To)>();
        var start = from;
        foreach (var range in covered.Where(r => r.To > from && r.From < to).OrderBy(r => r.From))
        {
            if (range.From > start)
            {
                gaps.Add((start, range.From));
            }

            if (range.To > start)
            {
                start = range.To;
            }
        }

        if (start < to)
        {
            gaps.Add((start, to));
        }

        return gaps;
    }

    /// <summary>
    /// An upper estimate of the bars one symbol has in [from, to): a 1m bar for every minute of the US extended
    /// session (04:00–20:00 New York, 960 a day) or one 1d bar, on five days of seven.
    /// </summary>
    public static double EstimateBars(string interval, DateTimeOffset from, DateTimeOffset to)
    {
        var perWeekday = SourceInterval(interval) == BarIntervals.OneDay ? 1 : 960;
        return Math.Max(0, (to - from).TotalDays) * perWeekday * 5 / 7;
    }

    /// <summary>
    /// Splits a backfill into requests that never ask a symbol for history it already holds, unless asking again is
    /// the cheaper choice. A request carries several symbols over one range and costs one budget right per page of
    /// 10 000 bars, however the bars split between its symbols; two requests cost at least a page each. So gaps are
    /// grouped by range, and two groups are joined into one request over both ranges only when the estimate says
    /// that costs fewer pages than sending them apart. Requests are ordered oldest range first, symbols A to Z.
    /// </summary>
    public static IReadOnlyList<BackfillPart> Plan(
        string interval,
        IEnumerable<(string Symbol, IReadOnlyList<(DateTimeOffset From, DateTimeOffset To)> Gaps)> needs)
    {
        var parts = needs
            .SelectMany(need => need.Gaps.Select(gap => (gap.From, gap.To, need.Symbol)))
            .GroupBy(gap => (gap.From, gap.To))
            .Select(group => new PlannedPart(group.Key.From, group.Key.To, group.Select(gap => gap.Symbol).ToHashSet(StringComparer.Ordinal)))
            .ToList();

        while (parts.Count > 1)
        {
            (int First, int Second, PlannedPart Joined, int Saving)? best = null;
            for (var i = 0; i < parts.Count; i++)
            {
                for (var j = i + 1; j < parts.Count; j++)
                {
                    var joined = parts[i].Join(parts[j]);
                    var saving = parts[i].Pages(interval) + parts[j].Pages(interval) - joined.Pages(interval);
                    if (saving > 0 && (best is null || saving > best.Value.Saving))
                    {
                        best = (i, j, joined, saving);
                    }
                }
            }

            if (best is not { } chosen)
            {
                break;
            }

            parts[chosen.First] = chosen.Joined;
            parts.RemoveAt(chosen.Second);
        }

        return parts
            .OrderBy(part => part.From)
            .ThenBy(part => part.To)
            .Select(part => new BackfillPart(part.From, part.To, part.Symbols.Order(StringComparer.Ordinal).ToList()))
            .ToList();
    }

    private sealed record PlannedPart(DateTimeOffset From, DateTimeOffset To, HashSet<string> Symbols)
    {
        public int Pages(string interval) =>
            Math.Max(1, (int)Math.Ceiling(Symbols.Count * EstimateBars(interval, From, To) / BarsPerPage));

        public PlannedPart Join(PlannedPart other) => new(
            From < other.From ? From : other.From,
            To > other.To ? To : other.To,
            [.. Symbols, .. other.Symbols]);
    }
}

/// <summary>One provider request of a backfill: these symbols over [From, To).</summary>
public sealed record BackfillPart(DateTimeOffset From, DateTimeOffset To, IReadOnlyList<string> Symbols);
