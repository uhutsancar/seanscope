using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Logging;
using Terminal.Contracts.Market;

namespace Terminal.Hosting;

/// <summary>A message that can never be processed (bad schema, broken payload): it is dead-lettered, not retried.</summary>
public sealed class PermanentMessageException(string reason) : Exception(reason);

/// <summary>
/// Shared by the Kafka consumers: a transient failure is retried in place up to five times with
/// exponential backoff and jitter while the offset stays put; if it still fails, the exception reaches
/// TransientRetry, which rebuilds the consumer from the committed offset. A permanent failure (an unreadable
/// message, or a statement PostgreSQL refuses for good) goes to dlq.v1 with its origin and the offset moves on.
/// </summary>
public sealed partial class ConsumerPolicy : IDisposable
{
    public const int MaxAttempts = 5;
    private static readonly TimeSpan BaseDelay = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan FlushTimeout = TimeSpan.FromSeconds(5);

    private static readonly Meter Meter = new("Terminal.Consumers");
    private static readonly Counter<long> Processed = Meter.CreateCounter<long>("consumer_processed_total");
    private static readonly Counter<long> Retries = Meter.CreateCounter<long>("consumer_retries_total");
    private static readonly Counter<long> DeadLettered = Meter.CreateCounter<long>("consumer_dead_lettered_total");
    private static readonly ConcurrentDictionary<(string Group, string Topic, int Partition), long> Lags = new();

    private readonly string consumerName;
    private readonly KeyValuePair<string, object?> tag;
    private readonly IProducer<string, byte[]> deadLetters;
    private readonly TimeProvider time;
    private readonly ILogger logger;
    private readonly DeadLetterReport deadLetterReport;

    static ConsumerPolicy() =>
        Meter.CreateObservableGauge("kafka_consumer_lag", () => Lags.Select(lag => new Measurement<long>(
            lag.Value,
            new KeyValuePair<string, object?>("group", lag.Key.Group),
            new KeyValuePair<string, object?>("topic", lag.Key.Topic),
            new KeyValuePair<string, object?>("partition", lag.Key.Partition))));

    public ConsumerPolicy(string consumerName, KafkaOptions kafka, TimeProvider time, ILogger logger)
    {
        this.consumerName = consumerName;
        tag = new("consumer", consumerName);
        deadLetters = new ProducerBuilder<string, byte[]>(KafkaSetup.ProducerConfig(kafka)).Build();
        this.time = time;
        this.logger = logger;
        deadLetterReport = new DeadLetterReport(time);
    }

    public static bool IsPermanent(Exception exception) =>
        exception is PermanentMessageException or JsonException || TransientRetry.IsPermanentDatabaseError(exception);

    public async Task HandleAsync(
        IConsumer<string, byte[]> consumer,
        ConsumeResult<string, byte[]> result,
        Func<ConsumeResult<string, byte[]>, CancellationToken, Task> handle,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await handle(result, cancellationToken);
                break;
            }
            catch (Exception exception) when (IsPermanent(exception))
            {
                await DeadLetterAsync(result, exception.Message, cancellationToken);
                break;
            }
            catch (Exception exception) when (attempt < MaxAttempts && TransientRetry.IsTransient(exception) && !cancellationToken.IsCancellationRequested)
            {
                Retries.Add(1, tag);
                LogRetrying(logger, consumerName, attempt, exception);
                await Task.Delay(Backoff(attempt), time, cancellationToken);
            }
        }

        Processed.Add(1, tag);
        RecordLag(consumer, result);
        ReportSuppressedDeadLetters(closing: false);
    }

    public void Dispose()
    {
        ReportSuppressedDeadLetters(closing: true);
        deadLetters.Flush(FlushTimeout);
        deadLetters.Dispose();
    }

    private void ReportSuppressedDeadLetters(bool closing)
    {
        if (deadLetterReport.TakeSummary(closing) is { } summary)
        {
            LogDeadLettersSummarised(logger, consumerName, summary.Count, DeadLetterReport.Window.TotalSeconds, summary.LastReason);
        }
    }

    private static TimeSpan Backoff(int attempt)
    {
        var ceiling = Math.Min(MaxDelay.TotalMilliseconds, BaseDelay.TotalMilliseconds * Math.Pow(2, attempt - 1));
        return TimeSpan.FromMilliseconds((ceiling / 2) + Random.Shared.NextDouble() * (ceiling / 2));
    }

    private async Task DeadLetterAsync(ConsumeResult<string, byte[]> source, string reason, CancellationToken cancellationToken)
    {
        var headers = new Headers
        {
            { "x-error", Encoding.UTF8.GetBytes(reason) },
            { "x-source-topic", Encoding.UTF8.GetBytes(source.Topic) },
            { "x-source-partition", Encoding.UTF8.GetBytes(source.Partition.Value.ToString(CultureInfo.InvariantCulture)) },
            { "x-source-offset", Encoding.UTF8.GetBytes(source.Offset.Value.ToString(CultureInfo.InvariantCulture)) },
            { "x-consumer", Encoding.UTF8.GetBytes(consumerName) },
            { "x-failed-at", Encoding.UTF8.GetBytes(time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture)) },
        };
        var value = source.Message.Value is { Length: <= MarketTopics.MaxMessageBytes } bytes ? bytes : [];
        await deadLetters.ProduceAsync(
            MarketTopics.DeadLetter,
            new Message<string, byte[]> { Key = source.Message.Key, Value = value, Headers = headers },
            cancellationToken);
        DeadLettered.Add(1, tag);
        if (deadLetterReport.ShouldLog(reason))
        {
            LogDeadLettered(logger, consumerName, source.TopicPartitionOffset.ToString(), reason);
        }
    }

    private void RecordLag(IConsumer<string, byte[]> consumer, ConsumeResult<string, byte[]> result)
    {
        var high = consumer.GetWatermarkOffsets(result.TopicPartition).High;
        if (high != Offset.Unset)
        {
            Lags[(consumerName, result.Topic, result.Partition.Value)] = Math.Max(0, high.Value - result.Offset.Value - 1);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Consumer} attempt {Attempt} failed; retrying")]
    private static partial void LogRetrying(ILogger logger, string consumer, int attempt, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Consumer} dead-lettered the message at {Position}: {Reason}")]
    private static partial void LogDeadLettered(ILogger logger, string consumer, string position, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Consumer} dead-lettered {Count} more message(s) within {Seconds} s; last reason: {Reason}")]
    private static partial void LogDeadLettersSummarised(ILogger logger, string consumer, long count, double seconds, string reason);
}
