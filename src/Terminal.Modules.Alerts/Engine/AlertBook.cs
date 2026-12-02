using Terminal.Modules.Alerts.Data;

namespace Terminal.Modules.Alerts.Engine;

/// <summary>
/// plan-06 §1 performance: the engine's in-memory alerts, per instrument and sorted by threshold. A quote only
/// looks at the alerts whose threshold lies between the previous price and this one, plus alerts that have not seen
/// a price yet. Not thread-safe: only the engine's consume loop touches it.
/// </summary>
internal sealed class AlertBook
{
    private static readonly Comparer<AlertState> ByThreshold = Comparer<AlertState>.Create((a, b) => a.Threshold.CompareTo(b.Threshold));

    private readonly Dictionary<Guid, InstrumentAlerts> instruments = [];
    private readonly Dictionary<Guid, Guid> instrumentByAlert = [];

    public int Count => instrumentByAlert.Count;

    public void Reset(IEnumerable<AlertState> alerts)
    {
        instruments.Clear();
        instrumentByAlert.Clear();
        foreach (var alert in alerts)
        {
            Upsert(alert);
        }
    }

    public void Upsert(AlertState alert)
    {
        Remove(alert.Id);
        if (alert.State == AlertStates.Disabled)
        {
            return;
        }

        if (!instruments.TryGetValue(alert.InstrumentId, out var bucket))
        {
            bucket = new InstrumentAlerts();
            instruments[alert.InstrumentId] = bucket;
        }

        if (alert.LastSide is null)
        {
            bucket.Unseen.Add(alert);
        }
        else
        {
            var index = bucket.Sorted.BinarySearch(alert, ByThreshold);
            bucket.Sorted.Insert(index < 0 ? ~index : index, alert);
        }

        instrumentByAlert[alert.Id] = alert.InstrumentId;
    }

    public void Remove(Guid alertId)
    {
        if (instrumentByAlert.Remove(alertId, out var instrumentId) && instruments.TryGetValue(instrumentId, out var bucket))
        {
            bucket.Sorted.RemoveAll(a => a.Id == alertId);
            bucket.Unseen.RemoveAll(a => a.Id == alertId);
        }
    }

    /// <summary>
    /// Fills <paramref name="into"/> with the alerts this price may change. The price is remembered only by
    /// <see cref="RecordPrice"/>, after the quote is handled, so a retried quote sees the same candidates.
    /// </summary>
    public void Candidates(Guid instrumentId, decimal price, List<AlertState> into)
    {
        into.Clear();
        if (!instruments.TryGetValue(instrumentId, out var bucket))
        {
            return;
        }

        into.AddRange(bucket.Unseen);
        if (bucket.LastPrice is not { } previous)
        {
            // First price after a (re)load: the price may have moved anywhere meanwhile.
            into.AddRange(bucket.Sorted);
        }
        else if (previous != price)
        {
            AddCrossed(bucket.Sorted, Math.Min(previous, price), Math.Max(previous, price), into);
        }
    }

    public void RecordPrice(Guid instrumentId, decimal price)
    {
        if (instruments.TryGetValue(instrumentId, out var bucket))
        {
            bucket.LastPrice = price;
        }
    }

    // The side changes for a threshold t exactly when low < t <= high (a price at the threshold counts as above).
    private static void AddCrossed(List<AlertState> sorted, decimal low, decimal high, List<AlertState> into)
    {
        var lo = 0;
        var hi = sorted.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) >>> 1;
            if (sorted[mid].Threshold > low)
            {
                hi = mid;
            }
            else
            {
                lo = mid + 1;
            }
        }

        for (var i = lo; i < sorted.Count && sorted[i].Threshold <= high; i++)
        {
            into.Add(sorted[i]);
        }
    }

    private sealed class InstrumentAlerts
    {
        public List<AlertState> Sorted { get; } = [];
        public List<AlertState> Unseen { get; } = [];
        public decimal? LastPrice { get; set; }
    }
}
