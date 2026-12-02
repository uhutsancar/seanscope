using System.Text.Json;
using Confluent.Kafka;
using Terminal.Contracts.Market;

namespace Terminal.MarketWorker.Kafka;

/// <summary>plan-03 §1 validation at the consumer edge: anything that fails here goes to dlq.v1 with the reason.</summary>
internal static class MarketMessages
{
    public static (MarketEvent? Event, string? Error) Read(ConsumeResult<string, byte[]> result, MarketEventType expected)
    {
        var value = result.Message.Value;
        if (value is null || value.Length == 0)
        {
            return (null, "empty message");
        }

        if (value.Length > MarketTopics.MaxMessageBytes)
        {
            return (null, "message exceeds 64 KB");
        }

        MarketEvent? marketEvent;
        try
        {
            marketEvent = JsonSerializer.Deserialize(value, MarketJsonContext.Default.MarketEvent);
        }
        catch (JsonException exception)
        {
            return (null, $"invalid JSON: {exception.Message}");
        }

        var error = marketEvent switch
        {
            null => "empty event",
            { SchemaVersion: not MarketEvent.CurrentSchemaVersion } => "unsupported schema version",
            _ when marketEvent.EventType != expected => $"expected a {expected} event",
            { EventType: MarketEventType.Trade, Price: not > 0 } or { EventType: MarketEventType.Trade, Quantity: not > 0 } =>
                "trade without a positive price or quantity",
            { EventType: MarketEventType.Trade, ProviderTradeId: null or "" } => "trade without a provider trade id",
            { EventType: MarketEventType.Quote, Bid: not > 0 } or { EventType: MarketEventType.Quote, Ask: not > 0 } =>
                "quote without a positive bid or ask",
            _ => null,
        };
        return error is null ? (marketEvent, null) : (null, error);
    }

    // Instrument ids are minted by each database's seed: a worker on another database writing to the same Kafka is
    // the usual source (a Docker stack and a local `dotnet run` side by side).
    public static string UnknownInstrument(Guid instrumentId) =>
        $"unknown instrument {instrumentId}; is a worker on another database writing to this Kafka?";
}
