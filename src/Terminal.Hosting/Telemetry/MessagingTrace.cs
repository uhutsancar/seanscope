using System.Diagnostics;
using System.Text;
using Confluent.Kafka;

namespace Terminal.Hosting.Telemetry;

/// <summary>
/// W3C trace context across Kafka (plan-07 §1): the producer span's id travels in a traceparent header, so an order's
/// HTTP request, outbox publish, fan-out and SignalR send land in one trace.
/// </summary>
public static class MessagingTrace
{
    public const string SourceName = "Terminal.Messaging";
    private const string TraceParentHeader = "traceparent";
    private static readonly ActivitySource Source = new(SourceName);

    /// <summary>The current span as a traceparent value, to be stored next to an outbox row.</summary>
    public static string? CurrentTraceParent() => Activity.Current?.Id;

    public static Activity? StartPublish(string topic, string? traceParent)
    {
        ActivityContext.TryParse(traceParent, null, isRemote: true, out var parent);
        var activity = Source.StartActivity($"{topic} publish", ActivityKind.Producer, parent);
        activity?.SetTag("messaging.system", "kafka");
        activity?.SetTag("messaging.destination.name", topic);
        return activity;
    }

    public static Headers? HeadersFor(Activity? activity) =>
        activity?.Id is { } id ? new Headers { { TraceParentHeader, Encoding.ASCII.GetBytes(id) } } : null;

    /// <summary>Starts a consumer span only for messages that carry a trace; untraced market data stays span-free.</summary>
    public static Activity? StartProcess(string operation, ConsumeResult<string, byte[]> result)
    {
        if (result.Message.Headers is not { } headers || !headers.TryGetLastBytes(TraceParentHeader, out var bytes)
            || !ActivityContext.TryParse(Encoding.ASCII.GetString(bytes), null, isRemote: true, out var parent))
        {
            return null;
        }

        var activity = Source.StartActivity($"{result.Topic} {operation}", ActivityKind.Consumer, parent);
        activity?.SetTag("messaging.system", "kafka");
        activity?.SetTag("messaging.source.name", result.Topic);
        return activity;
    }
}
