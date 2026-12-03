using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Options;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.MarketWorker.Quotes;

namespace Terminal.MarketWorker.Kafka;

/// <summary>
/// One idempotent producer for the worker; messages are keyed by instrument id (one partition per instrument). Every
/// raw quote is also offered to the conflator that feeds market.quotes.live.v1.
/// </summary>
internal sealed partial class MarketProducer(IOptions<KafkaOptions> options, QuoteConflator conflator, ILogger<MarketProducer> logger) : IDisposable
{
    private static readonly TimeSpan FlushTimeout = TimeSpan.FromSeconds(5);

    // While Kafka is away every queued message fails; one log line per this many keeps the log readable.
    private const long LogEveryFailures = 10_000;

    private readonly IProducer<string, byte[]> producer =
        new ProducerBuilder<string, byte[]>(KafkaSetup.ProducerConfig(options.Value)).Build();

    private long failed;

    public long FailedDeliveries => Interlocked.Read(ref failed);

    /// <summary>Fire-and-forget for the high-rate feed; delivery failures are counted and logged, never thrown here.</summary>
    public void Enqueue(string topic, MarketEvent marketEvent)
    {
        if (topic == MarketTopics.Quotes)
        {
            conflator.Offer(marketEvent);
        }

        Produce(topic, marketEvent);
    }

    /// <summary>The conflated live quotes go out here, so they are not offered to the conflator again.</summary>
    public void EnqueueLiveQuote(MarketEvent quote) => Produce(MarketTopics.QuotesLive, quote);

    private void Produce(string topic, MarketEvent marketEvent)
    {
        var message = Message(marketEvent.InstrumentId, JsonSerializer.SerializeToUtf8Bytes(marketEvent, MarketJsonContext.Default.MarketEvent));
        try
        {
            producer.Produce(topic, message, report =>
            {
                if (report.Error.IsError)
                {
                    CountFailure(topic, report.Error.Reason);
                }
            });
        }
        catch (ProduceException<string, byte[]> exception) when (exception.Error.Code == ErrorCode.Local_QueueFull)
        {
            // Live ticks are perishable: with the local queue full (Kafka unreachable) the newest is dropped, not queued.
            CountFailure(topic, exception.Error.Reason);
        }
    }

    public async Task PublishBarsAsync(IReadOnlyList<BarEvent> bars, CancellationToken cancellationToken)
    {
        if (bars.Count == 0)
        {
            return;
        }

        await Task.WhenAll(bars.Select(bar => producer.ProduceAsync(
            MarketTopics.Bars,
            Message(bar.InstrumentId, JsonSerializer.SerializeToUtf8Bytes(bar, MarketJsonContext.Default.BarEvent)),
            cancellationToken)));
    }

    public async Task PublishSnapshotsAsync(IReadOnlyList<SnapshotEvent> snapshots, CancellationToken cancellationToken)
    {
        await Task.WhenAll(snapshots.Select(snapshot => producer.ProduceAsync(
            MarketTopics.Snapshots,
            Message(snapshot.InstrumentId, JsonSerializer.SerializeToUtf8Bytes(snapshot, MarketJsonContext.Default.SnapshotEvent)),
            cancellationToken)));
    }

    /// <summary>A provider payload that fails its schema goes to dlq.v1 with the provider and the reason.</summary>
    public Task DeadLetterPayloadAsync(string provider, ReadOnlyMemory<byte> payload, string reason, CancellationToken cancellationToken)
    {
        var headers = new Headers
        {
            { "x-error", Encoding.UTF8.GetBytes(reason) },
            { "x-source-provider", Encoding.UTF8.GetBytes(provider) },
        };
        var value = payload.Length <= MarketTopics.MaxMessageBytes ? payload.ToArray() : payload[..MarketTopics.MaxMessageBytes].ToArray();
        return producer.ProduceAsync(
            MarketTopics.DeadLetter,
            new Message<string, byte[]> { Key = provider, Value = value, Headers = headers },
            cancellationToken);
    }

    public void Dispose()
    {
        producer.Flush(FlushTimeout);
        producer.Dispose();
    }

    private void CountFailure(string topic, string reason)
    {
        var count = Interlocked.Increment(ref failed);
        if (count % LogEveryFailures == 1)
        {
            LogDeliveryFailed(logger, topic, reason, count);
        }
    }

    private static Message<string, byte[]> Message(Guid instrumentId, byte[] value) =>
        new() { Key = instrumentId.ToString(), Value = value };

    [LoggerMessage(Level = LogLevel.Warning, Message = "delivery to {Topic} failed: {Reason} ({Count} failures so far)")]
    private static partial void LogDeliveryFailed(ILogger logger, string topic, string reason, long count);
}
