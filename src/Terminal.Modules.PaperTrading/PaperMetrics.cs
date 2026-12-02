using System.Diagnostics.Metrics;
using Terminal.Hosting.Telemetry;

namespace Terminal.Modules.PaperTrading;

internal sealed class PaperMetrics
{
    public const string MeterName = "Terminal.PaperTrading";
    private readonly Counter<long> mismatches;
    private readonly Histogram<double> orderAccept;
    private readonly Histogram<double> fillToClient;
    private long outboxAgeMilliseconds;

    public PaperMetrics(IMeterFactory meters)
    {
        var meter = meters.Create(MeterName);
        var buckets = new InstrumentAdvice<double> { HistogramBucketBoundaries = TelemetrySetup.LatencyBuckets };
        mismatches = meter.CreateCounter<long>("paper_reconciliation_mismatches_total", description: "Reconciliation checks that did not hold.");
        orderAccept = meter.CreateHistogram("order_accept_duration_seconds", "s", "Order placement handling time, request to response.", null, buckets);
        fillToClient = meter.CreateHistogram("fill_to_client_seconds", "s", "Fill commit to the account SignalR signal.", null, buckets);
        meter.CreateObservableGauge(
            "outbox_oldest_age_seconds",
            () => new Measurement<double>(Volatile.Read(ref outboxAgeMilliseconds) / 1000.0, new KeyValuePair<string, object?>("module", "paper")),
            unit: "s",
            description: "Age of the oldest outbox event not yet published.");
    }

    public void RecordMismatch(string check) => mismatches.Add(1, new KeyValuePair<string, object?>("check", check));

    public void RecordOutboxAge(TimeSpan age) => Volatile.Write(ref outboxAgeMilliseconds, (long)age.TotalMilliseconds);

    public void RecordOrderAccept(TimeSpan duration) => orderAccept.Record(duration.TotalSeconds);

    public void RecordFillToClient(TimeSpan delay) => fillToClient.Record(delay.TotalSeconds);
}
