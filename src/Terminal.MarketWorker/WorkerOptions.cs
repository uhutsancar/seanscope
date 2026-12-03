using System.ComponentModel.DataAnnotations;
using Terminal.Contracts.Market;

namespace Terminal.MarketWorker;

public sealed class SyntheticOptions
{
    public const string Section = "Synthetic";

    public int Seed { get; init; } = 42;

    /// <summary>Both markets count as open around the clock (development default).</summary>
    public bool AlwaysOpen { get; init; } = true;

    [Range(0, 365)]
    public int BackfillDays { get; init; } = 30;

    /// <summary>Test mode only: shares of trades re-sent, reordered or delivered late. All zero by default.</summary>
    [Range(0, 1)]
    public double DuplicateRate { get; init; }

    [Range(0, 1)]
    public double OutOfOrderRate { get; init; }

    [Range(0, 1)]
    public double LateRate { get; init; }
}

public sealed class BarBuilderOptions
{
    public const string Section = "BarBuilder";

    /// <summary>A trade for a closed bar is accepted for this long after the bucket ends.</summary>
    public TimeSpan LateWindow { get; init; } = BarIntervals.DefaultLateWindow;

    /// <summary>An open bar is published at most this often; closes and revisions go out at once.</summary>
    public TimeSpan OpenBarPublishInterval { get; init; } = TimeSpan.FromMilliseconds(250);
}
