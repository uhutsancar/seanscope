using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Text;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Terminal.Hosting.Telemetry;
using Terminal.IntegrationTests.Infrastructure;
using Terminal.Modules.PaperTrading;
using Terminal.Modules.PaperTrading.Data;
using Terminal.Modules.PaperTrading.Messaging;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>One trace from the order request to the account fan-out, the order metric, client telemetry.</summary>
public sealed class TelemetryTests(ApiFixture api)
{
    private static readonly TimeSpan DeliveryTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(5);
    private const int MaxAttempts = 6;
    private readonly PaperKit kit = new(api);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_order_request_trace_reaches_the_outbox_kafka_and_the_account_fan_out()
    {
        var traceId = ActivityTraceId.CreateRandom();
        var stopped = new ConcurrentBag<Activity>();
        using var listener = ListenTo(traceId, stopped);
        using var user = await kit.CreateUserAsync(Ct);
        var instrument = await kit.InstrumentAsync("BIST:GARAN", Ct);

        // The account fan-out joins its group at the latest offset, so an early event can pass unseen: retry.
        Activity? fanOut = null;
        for (var attempt = 0; attempt < MaxAttempts && fanOut is null; attempt++)
        {
            var headers = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Idempotency-Key"] = Guid.NewGuid().ToString(),
                ["traceparent"] = $"00-{traceId}-{ActivitySpanId.CreateRandom()}-01",
            };
            using var response = await user.Session.PostAsync(PaperKit.OrdersPath, PaperKit.Limit(instrument, "buy", 1, 1m), headers, Ct);
            response.StatusCode.ShouldBe(HttpStatusCode.Created);
            fanOut = await WaitForAsync(() => stopped.FirstOrDefault(a => a.OperationName == $"{PaperTopics.Orders} account fan-out"), AttemptTimeout);
        }

        fanOut.ShouldNotBeNull();
        var row = await kit.ReadAsync(db => db.Outbox.AsNoTracking()
            .Where(o => o.AggregateId == user.AccountId && o.EventType == OrderEvents.Accepted)
            .OrderBy(o => o.CreatedAt)
            .Select(o => new { o.Id, o.TraceParent }).FirstAsync(Ct));
        row.TraceParent.ShouldNotBeNull().ShouldContain(traceId.ToString());
        var kafkaTraceParent = await ReadTraceParentAsync(row.Id);
        kafkaTraceParent.ShouldNotBeNull().ShouldContain(traceId.ToString());
        // The publish span ends with the producer's delivery report, which can arrive after the consumer already has
        // the message: wait for it rather than expect it the moment the fan-out ended.
        var publish = await WaitForAsync(() => stopped.FirstOrDefault(a => a.OperationName == $"{PaperTopics.Orders} publish"), AttemptTimeout);
        publish.ShouldNotBeNull();
    }

    [Fact]
    public async Task Placing_an_order_records_its_accept_duration()
    {
        var recorded = new ConcurrentBag<double>();
        using var meters = new MeterListener();
        meters.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == PaperMetrics.MeterName && instrument.Name == "order_accept_duration_seconds")
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meters.SetMeasurementEventCallback<double>((_, value, _, _) => recorded.Add(value));
        meters.Start();
        using var user = await kit.CreateUserAsync(Ct);
        var instrument = await kit.InstrumentAsync("BIST:GARAN", Ct);

        await PaperKit.PlaceAcceptedAsync(user, PaperKit.Limit(instrument, "buy", 1, 1m), Ct);

        recorded.ShouldNotBeEmpty();
        recorded.ShouldAllBe(seconds => seconds > 0 && seconds < DeliveryTimeout.TotalSeconds);
    }

    [Fact]
    public async Task Client_telemetry_takes_bounded_numbers_from_signed_in_users_only()
    {
        using var anonymous = api.Factory.CreateSession("10.200.7.1");
        using (var refused = await anonymous.PostAsync("/api/telemetry", Batch(12.5), Ct))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        using var user = await kit.CreateUserAsync(Ct);
        using (var accepted = await user.Session.PostAsync("/api/telemetry", Batch(12.5, 48), Ct))
        {
            accepted.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        using (var negative = await user.Session.PostAsync("/api/telemetry", Batch(-1), Ct))
        {
            negative.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        using var tooMany = await user.Session.PostAsync("/api/telemetry", Batch([.. Enumerable.Repeat(10.0, 51)]), Ct);
        tooMany.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    private static object Batch(params double[] clickToPaintMs) => new { clickToPaintMs };

    private static ActivityListener ListenTo(ActivityTraceId traceId, ConcurrentBag<Activity> stopped)
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "Microsoft.AspNetCore" or MessagingTrace.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.TraceId == traceId)
                {
                    stopped.Add(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private async Task<string?> ReadTraceParentAsync(Guid eventId)
    {
        var config = new ConsumerConfig
        {
            BootstrapServers = api.Messaging.KafkaBootstrapServers,
            GroupId = $"test-trace-reader-{Guid.NewGuid():N}",
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false,
        };
        using var consumer = new ConsumerBuilder<string, byte[]>(config).Build();
        consumer.Subscribe(PaperTopics.Orders);
        var needle = Encoding.UTF8.GetBytes(eventId.ToString());
        var deadline = DateTimeOffset.UtcNow + DeliveryTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (consumer.Consume(Poll) is { } result && result.Message.Value.AsSpan().IndexOf(needle) >= 0)
            {
                consumer.Close();
                return result.Message.Headers.TryGetLastBytes("traceparent", out var bytes) ? Encoding.ASCII.GetString(bytes) : null;
            }
        }

        consumer.Close();
        return null;
    }

    private static async Task<T?> WaitForAsync<T>(Func<T?> probe, TimeSpan timeout)
        where T : class
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (probe() is { } found)
            {
                return found;
            }

            await Task.Delay(Poll, Ct);
        }

        return null;
    }
}
