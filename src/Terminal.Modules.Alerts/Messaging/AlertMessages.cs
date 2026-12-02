using System.Globalization;
using System.Text.Json.Serialization;
using MessagePack;

namespace Terminal.Modules.Alerts.Messaging;

public static class AlertTopics
{
    public const string Triggered = "alerts.triggered.v1";
}

/// <summary>An alert firing on alerts.triggered.v1, keyed by user; the browser gets the same fields as a toast.</summary>
public sealed record AlertTriggeredMessage(
    Guid EventId,
    Guid AlertId,
    Guid UserId,
    Guid InstrumentId,
    string Condition,
    decimal Threshold,
    decimal Price,
    DateTimeOffset TriggeredAt);

/// <summary>What the browser receives on /hubs/alerts; keys and decimal strings follow the market hub's messages.</summary>
[MessagePackObject]
public sealed record AlertNotice(
    [property: Key("alertId")] Guid AlertId,
    [property: Key("instrumentId")] Guid InstrumentId,
    [property: Key("condition")] string Condition,
    [property: Key("threshold")] string Threshold,
    [property: Key("price")] string Price,
    [property: Key("triggeredAt")] long TriggeredAt)
{
    public static AlertNotice From(AlertTriggeredMessage message) => new(
        message.AlertId,
        message.InstrumentId,
        message.Condition,
        message.Threshold.ToString(CultureInfo.InvariantCulture),
        message.Price.ToString(CultureInfo.InvariantCulture),
        message.TriggeredAt.ToUnixTimeMilliseconds());
}

[JsonSourceGenerationOptions(System.Text.Json.JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(AlertTriggeredMessage))]
internal sealed partial class AlertJsonContext : JsonSerializerContext;
