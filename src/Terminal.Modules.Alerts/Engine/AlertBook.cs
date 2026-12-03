using Terminal.Modules.Alerts.Data;

namespace Terminal.Modules.Alerts.Engine;

/// <summary>
/// Performance: the engine's in-memory alerts, per instrument and sorted by threshold. A quote only
/// looks at the alerts whose threshold lies between the previous price and this one, plus fresh alerts: those
/// loaded or changed since the instrument's last price, which the next price checks whatever its range. An alert
/// created with a side (the API records it from the latest quote) may otherwise sit outside the range of the first
/// prices the engine sees, and a crossing between its creation and its loading would never be looked at.
/// Not thread-safe: only the engine's consume loop touches it.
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

        bucket.Fresh.Add(alert);
        instrumentByAlert[alert.Id] = alert.InstrumentId;
    }

    public void Remove(Guid alertId)
    {
        if (instrumentByAlert.Remove(alertId, out var instrumentId) && instruments.TryGetValue(instrumentId, out var bucket))
        {
            bucket.Sorted.RemoveAll(a => a.Id == alertId);
            bucket.Fresh.RemoveAll(a => a.Id == alertId);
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

        into.AddRange(bucket.Fresh);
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

    /// <summary>
    /// Every fresh alert has now been checked against this price: those that know their side join the sorted list,
    /// so from here on only a price crossing their threshold looks at them. An alert without a side stays fresh.
    /// </summary>
    public void RecordPrice(Guid instrumentId, decimal price)
    {
        if (!instruments.TryGetValue(instrumentId, out var bucket))
        {
            return;
        }

        bucket.LastPrice = price;
        foreach (var alert in bucket.Fresh.Where(a => a.LastSide is not null))
        {
            var index = bucket.Sorted.BinarySearch(alert, ByThreshold);
            bucket.Sorted.Insert(index < 0 ? ~index : index, alert);
        }

        bucket.Fresh.RemoveAll(a => a.LastSide is not null);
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
        public List<AlertState> Fresh { get; } = [];
        public decimal? LastPrice { get; set; }
    }
}
