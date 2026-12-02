namespace Terminal.Modules.Alerts.Data;

public static class AlertConditions
{
    public const string CrossesAbove = "crosses_above";
    public const string CrossesBelow = "crosses_below";

    public static bool IsValid(string? value) => value is CrossesAbove or CrossesBelow;
}

public static class AlertStates
{
    public const string Armed = "armed";
    public const string Triggered = "triggered";
    public const string Disabled = "disabled";
}

public static class RearmModes
{
    public const string Once = "once";
    public const string Auto = "auto";

    public static bool IsValid(string? value) => value is Once or Auto;
}

public static class PriceSides
{
    public const string Above = "above";
    public const string Below = "below";
}

internal sealed class PriceAlert
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public Guid InstrumentId { get; init; }
    public required string Feed { get; init; }
    public required string Condition { get; set; }
    public decimal Threshold { get; set; }
    public required string State { get; set; }
    public int CooldownSeconds { get; set; }
    public required string Rearm { get; set; }
    public string? LastSide { get; set; }
    public DateTimeOffset? LastTriggeredAt { get; set; }
    public int Version { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class AlertEvent
{
    public Guid Id { get; init; }
    public Guid AlertId { get; init; }
    public Guid TriggerEventId { get; init; }
    public decimal Price { get; init; }
    public DateTimeOffset TriggeredAt { get; init; }
}

internal sealed class AlertOutboxMessage
{
    public Guid Id { get; init; }
    public Guid AggregateId { get; init; }
    public required string EventType { get; init; }
    public required string Payload { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? PublishedAt { get; init; }
}

internal sealed class AlertInboxEntry
{
    public required string Consumer { get; init; }
    public Guid EventId { get; init; }
    public DateTimeOffset ProcessedAt { get; init; }
}
