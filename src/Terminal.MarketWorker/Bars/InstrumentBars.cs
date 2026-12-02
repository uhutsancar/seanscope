using Terminal.Contracts.Market;

namespace Terminal.MarketWorker.Bars;

/// <summary>Everything the bar builder keeps for one (feed, instrument) between batches.</summary>
internal sealed class InstrumentBars(string feed, Guid instrumentId, MarketCalendar calendar, TimeSpan lateWindow)
{
    private readonly Dictionary<string, (Bucket Bucket, StoredBar? Closed)> derived = [];
    private readonly Dictionary<string, DateTimeOffset> lastOpenPublish = [];

    public string Feed { get; } = feed;
    public Guid InstrumentId { get; } = instrumentId;
    public MarketCalendar Calendar { get; } = calendar;
    public MinuteBarEngine Engine { get; } = new(calendar, lateWindow);
    public int Partition { get; set; }
    public long LastSeq { get; set; }
    public List<BarChange> Pending { get; } = [];
    public List<(DateTimeOffset BucketStart, string TradeId)> NewlySeen { get; } = [];

    /// <summary>An open bar changed but was not published yet (publication is throttled).</summary>
    public bool OpenDirty { get; set; }

    /// <summary>Monotonic per stream and across restarts: never below the wall clock in microseconds.</summary>
    public long NextSeq(DateTimeOffset now)
    {
        LastSeq = Math.Max(LastSeq + 1, now.ToUnixTimeMilliseconds() * 1000);
        return LastSeq;
    }

    public bool ShouldPublishOpen(string interval, DateTimeOffset now, TimeSpan every) =>
        !lastOpenPublish.TryGetValue(interval, out var last) || now - last >= every;

    public void MarkOpenPublished(string interval, DateTimeOffset now) => lastOpenPublish[interval] = now;

    public bool TryGetDerived(string interval, out Bucket bucket, out StoredBar? closed)
    {
        var found = derived.TryGetValue(interval, out var entry);
        (bucket, closed) = entry;
        return found;
    }

    public void RememberDerived(string interval, Bucket bucket, StoredBar? closed) => derived[interval] = (bucket, closed);

    public void ForgetDerived(string interval) => derived.Remove(interval);

    /// <summary>The current derived bar: its stored closed minutes merged with the open minute.</summary>
    public BarAccumulator MergeOpen(string interval, Bucket bucket, MinuteBar open) =>
        TryGetDerived(interval, out var known, out var closed) && known.Start == bucket.Start && closed is not null
            ? BarAccumulator.Merge(closed.ToAccumulator(open.Bucket.Start), open.Values)
            : open.Values.Copy();

    public BarEvent ToEvent(string interval, Bucket bucket, BarAccumulator values, int revision, bool isFinal, MarketEventType type, string source, long seq, DateTimeOffset now) => new()
    {
        EventId = Guid.CreateVersion7(now),
        EventType = type,
        InstrumentId = InstrumentId,
        Feed = Feed,
        Interval = interval,
        BucketStart = bucket.Start,
        Open = values.Open,
        High = values.High,
        Low = values.Low,
        Close = values.Close,
        Volume = values.Volume,
        TradeCount = values.TradeCount,
        Revision = revision,
        Source = source,
        SessionDate = bucket.SessionDate,
        IsFinal = isFinal,
        Seq = seq,
    };
}
