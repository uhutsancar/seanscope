using System.Diagnostics.Metrics;
using Terminal.Hosting.Telemetry;

namespace Terminal.Modules.MarketRead;

/// <summary>Where a bar page came from: the result tag of bars_page_requests_total.</summary>
internal static class BarPageSource
{
    public const string Cached = "cached";
    public const string Shared = "shared";
    public const string Loaded = "loaded";
}

/// <summary>Metrics of the read side: live fan-out, SignalR clients, the Redis cache and bar pages.</summary>
internal sealed class MarketReadMetrics
{
    public const string MeterName = "Terminal.MarketRead";
    private const double MillisecondsPerSecond = 1000;
    private static readonly KeyValuePair<string, object?> HitTag = new("result", "hit");
    private static readonly KeyValuePair<string, object?> MissTag = new("result", "miss");

    private readonly Histogram<double> eventAge;
    private readonly Histogram<double> ingestToClient;
    private readonly Counter<long> messagesSent;
    private readonly Counter<long> slowClients;
    private readonly Counter<long> resyncs;
    private readonly Counter<long> cacheLookups;
    private readonly Counter<long> barPages;
    private readonly Counter<long> fanoutConsumed;
    private readonly TimeProvider time;
    private Func<int> connections = () => 0;
    private Func<IEnumerable<(string Feed, string Status, long HeartbeatAtMs)>> feeds = () => [];

    public MarketReadMetrics(IMeterFactory meters, TimeProvider time)
    {
        this.time = time;
        var meter = meters.Create(MeterName);
        var buckets = new InstrumentAdvice<double> { HistogramBucketBoundaries = TelemetrySetup.LatencyBuckets };
        eventAge = meter.CreateHistogram("market_event_age_seconds", "s", "Exchange time to SignalR send.", null, buckets);
        ingestToClient = meter.CreateHistogram("market_ingest_to_client_seconds", "s", "Worker receive time to SignalR send.", null, buckets);
        messagesSent = meter.CreateCounter<long>("signalr_messages_sent_total", description: "Market hub messages written to clients.");
        slowClients = meter.CreateCounter<long>("signalr_slow_clients_total", description: "Send queue overflows (oldest updates dropped).");
        resyncs = meter.CreateCounter<long>("signalr_resync_total", description: "Resync requests sent to clients.");
        cacheLookups = meter.CreateCounter<long>("redis_cache_lookups_total", description: "Redis cache reads by cache and hit/miss.");
        barPages = meter.CreateCounter<long>("bars_page_requests_total", description: "Bar page requests: from the settled-page cache, sharing an in-flight query or loaded.");
        fanoutConsumed = meter.CreateCounter<long>("fanout_messages_consumed_total", description: "Messages the live fan-out read from Kafka, by topic, watched or not.");
        meter.CreateObservableGauge("signalr_connections", () => connections(), description: "Open market hub connections.");
        meter.CreateObservableGauge("market_feed_status", ObserveFeedStatus, description: "1 for each feed's current status (live, stale, closed, disconnected, ...).");
        meter.CreateObservableGauge("market_feed_heartbeat_age_seconds", ObserveHeartbeatAge, "s", "Time since the worker's last feed heartbeat.");
    }

    public void ObserveConnections(Func<int> count) => connections = count;

    public void ObserveFeeds(Func<IEnumerable<(string Feed, string Status, long HeartbeatAtMs)>> current) => feeds = current;

    public void RecordSent(long nowMs, long? asOfMs, long ingestedAtMs)
    {
        messagesSent.Add(1);
        if (asOfMs is { } asOf)
        {
            eventAge.Record((nowMs - asOf) / MillisecondsPerSecond);
        }

        if (ingestedAtMs > 0)
        {
            ingestToClient.Record((nowMs - ingestedAtMs) / MillisecondsPerSecond);
        }
    }

    public void RecordSlowClient()
    {
        slowClients.Add(1);
        resyncs.Add(1);
    }

    public void RecordCacheLookup(string cache, bool hit) =>
        cacheLookups.Add(1, new KeyValuePair<string, object?>("cache", cache), hit ? HitTag : MissTag);

    public void RecordFanoutConsumed(string topic) => fanoutConsumed.Add(1, new KeyValuePair<string, object?>("topic", topic));

    public void RecordBarPage(string source) => barPages.Add(1, new KeyValuePair<string, object?>("result", source));

    private IEnumerable<Measurement<int>> ObserveFeedStatus() => feeds().Select(feed => new Measurement<int>(
        1, new KeyValuePair<string, object?>("feed", feed.Feed), new KeyValuePair<string, object?>("status", feed.Status)));

    private IEnumerable<Measurement<double>> ObserveHeartbeatAge()
    {
        var nowMs = time.GetUtcNow().ToUnixTimeMilliseconds();
        return feeds().Select(feed => new Measurement<double>(
            (nowMs - feed.HeartbeatAtMs) / MillisecondsPerSecond, new KeyValuePair<string, object?>("feed", feed.Feed)));
    }
}
