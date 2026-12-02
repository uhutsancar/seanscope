using System.Diagnostics;
using System.Text;
using Confluent.Kafka;
using Shouldly;
using Terminal.Hosting.Telemetry;
using Xunit;

namespace Terminal.UnitTests;

public sealed class MessagingTraceTests : IDisposable
{
    private readonly ActivityListener listener = new()
    {
        ShouldListenTo = source => source.Name == MessagingTrace.SourceName,
        Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
    };

    public MessagingTraceTests() => ActivitySource.AddActivityListener(listener);

    public void Dispose() => listener.Dispose();

    [Fact]
    public void A_published_message_carries_the_stored_trace_to_its_consumer()
    {
        var traceId = ActivityTraceId.CreateRandom();
        var stored = $"00-{traceId}-{ActivitySpanId.CreateRandom()}-01";

        using var publish = MessagingTrace.StartPublish("paper.orders.v1", stored);
        var headers = MessagingTrace.HeadersFor(publish).ShouldNotBeNull();
        using var process = MessagingTrace.StartProcess("fan-out", Received(headers));

        publish.ShouldNotBeNull().TraceId.ShouldBe(traceId);
        process.ShouldNotBeNull().TraceId.ShouldBe(traceId);
        process.ParentSpanId.ShouldBe(publish.SpanId);
    }

    [Fact]
    public void A_message_without_a_trace_header_starts_no_span()
    {
        MessagingTrace.StartProcess("fan-out", Received(null)).ShouldBeNull();
        MessagingTrace.StartProcess("fan-out", Received([new Header("traceparent", Encoding.ASCII.GetBytes("not-a-trace"))])).ShouldBeNull();
    }

    [Fact]
    public void A_row_without_a_stored_trace_publishes_as_a_new_root()
    {
        using var publish = MessagingTrace.StartPublish("paper.orders.v1", null);

        publish.ShouldNotBeNull().ParentSpanId.ShouldBe(default);
    }

    private static ConsumeResult<string, byte[]> Received(Headers? headers)
    {
        var copy = new Headers();
        foreach (var header in headers ?? [])
        {
            copy.Add(header.Key, header.GetValueBytes());
        }

        return new ConsumeResult<string, byte[]>
        {
            Topic = "paper.orders.v1",
            Message = new Message<string, byte[]> { Key = "k", Value = [], Headers = copy },
        };
    }
}
