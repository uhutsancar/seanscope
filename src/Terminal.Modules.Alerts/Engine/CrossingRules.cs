using Terminal.Modules.Alerts.Data;

namespace Terminal.Modules.Alerts.Engine;

/// <summary>The part of an alert the trigger rule reads; the engine keeps one per alert in memory.</summary>
internal sealed record AlertState(
    Guid Id,
    Guid UserId,
    Guid InstrumentId,
    string Feed,
    string Condition,
    decimal Threshold,
    string State,
    int CooldownSeconds,
    string Rearm,
    string? LastSide,
    DateTimeOffset? LastTriggeredAt);

internal readonly record struct CrossingOutcome(bool Triggered, string? Side, string State)
{
    public bool Changes(AlertState alert) => Triggered || Side != alert.LastSide || State != alert.State;
}

/// <summary>
/// plan-06 §1 threshold crossing. A price at the threshold counts as above. The first price an alert sees only
/// records the side. An auto alert in cooldown keeps tracking the side, so once the cooldown is over the next
/// crossing in its direction triggers again; crossing back after the cooldown shows it as armed.
/// </summary>
internal static class CrossingRules
{
    public static string SideOf(decimal price, decimal threshold) => price >= threshold ? PriceSides.Above : PriceSides.Below;

    public static CrossingOutcome Evaluate(AlertState alert, decimal price, DateTimeOffset now)
    {
        if (alert.State == AlertStates.Disabled)
        {
            return new(false, alert.LastSide, alert.State);
        }

        var side = SideOf(price, alert.Threshold);
        if (alert.LastSide is null || alert.LastSide == side)
        {
            return new(false, side, alert.State);
        }

        var inDirection = side == (alert.Condition == AlertConditions.CrossesAbove ? PriceSides.Above : PriceSides.Below);
        var rearmed = alert.State == AlertStates.Triggered && alert.Rearm == RearmModes.Auto && CooldownOver(alert, now);
        if (alert.State == AlertStates.Armed || rearmed)
        {
            return inDirection ? new(true, side, AlertStates.Triggered) : new(false, side, AlertStates.Armed);
        }

        return new(false, side, alert.State);
    }

    private static bool CooldownOver(AlertState alert, DateTimeOffset now) =>
        alert.LastTriggeredAt is not { } at || now >= at.AddSeconds(alert.CooldownSeconds);
}
