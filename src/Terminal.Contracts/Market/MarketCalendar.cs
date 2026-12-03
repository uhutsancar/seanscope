using NodaTime;

namespace Terminal.Contracts.Market;

/// <summary>
/// BIST trades 10:00–18:00 Europe/Istanbul, US 09:30–16:00 America/New_York, weekdays only.
/// Daylight-saving shifts come from the tz database through NodaTime, never from a hand-written offset.
/// With AlwaysOpen every instant counts as in session (synthetic development mode).
/// </summary>
public sealed class MarketCalendar
{
    private static readonly IDateTimeZoneProvider Zones = DateTimeZoneProviders.Tzdb;

    private MarketCalendar(string market, DateTimeZone zone, LocalTime open, LocalTime close, bool alwaysOpen)
    {
        Market = market;
        Zone = zone;
        Open = open;
        Close = close;
        AlwaysOpen = alwaysOpen;
    }

    public string Market { get; }
    public DateTimeZone Zone { get; }
    public LocalTime Open { get; }
    public LocalTime Close { get; }
    public bool AlwaysOpen { get; }

    public static MarketCalendar For(string market, bool alwaysOpen) => market switch
    {
        Markets.Bist => new(market, Zones["Europe/Istanbul"], new LocalTime(10, 0), new LocalTime(18, 0), alwaysOpen),
        Markets.Us => new(market, Zones["America/New_York"], new LocalTime(9, 30), new LocalTime(16, 0), alwaysOpen),
        _ => throw new ArgumentOutOfRangeException(nameof(market), market, "Unknown market."),
    };

    public bool IsOpen(DateTimeOffset instant)
    {
        if (AlwaysOpen)
        {
            return true;
        }

        var local = Instant.FromDateTimeOffset(instant).InZone(Zone);
        return local.DayOfWeek is not (IsoDayOfWeek.Saturday or IsoDayOfWeek.Sunday)
            && local.TimeOfDay >= Open
            && local.TimeOfDay < Close;
    }

    /// <summary>The market-local calendar date an instant belongs to.</summary>
    public DateOnly SessionDate(DateTimeOffset instant)
    {
        var date = Instant.FromDateTimeOffset(instant).InZone(Zone).Date;
        return new DateOnly(date.Year, date.Month, date.Day);
    }

    /// <summary>A daily bucket starts at that session's opening instant, expressed in UTC.</summary>
    public DateTimeOffset SessionOpen(DateOnly sessionDate) => AtLocal(sessionDate, Open);

    /// <summary>When the session's daily bar can no longer change: the close, or local midnight when always open.</summary>
    public DateTimeOffset SessionEnd(DateOnly sessionDate) =>
        AlwaysOpen ? AtLocal(sessionDate.AddDays(1), LocalTime.Midnight) : AtLocal(sessionDate, Close);

    /// <summary>Local midnight that starts the date, in UTC: every instant whose SessionDate is that date lies in [DayStart(d), DayStart(d + 1)).</summary>
    public DateTimeOffset DayStart(DateOnly date) => AtLocal(date, LocalTime.Midnight);

    // Always UTC: bucket starts are stored as timestamptz, which only accepts an offset of zero.
    private DateTimeOffset AtLocal(DateOnly date, LocalTime time) =>
        new LocalDate(date.Year, date.Month, date.Day).At(time).InZoneLeniently(Zone).ToDateTimeOffset().ToUniversalTime();
}
