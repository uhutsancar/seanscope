using Terminal.Contracts.Market;

namespace Terminal.MarketWorker.Bars;

internal enum BarChangeKind
{
    Updated,
    Closed,
    Revised,
}

internal sealed record MinuteBar(Bucket Bucket, BarAccumulator Values, int Revision, bool IsFinal);

internal readonly record struct BarChange(BarChangeKind Kind, MinuteBar Bar);

internal readonly record struct TradeTick(
    string TradeId,
    DateTimeOffset ExchangeTime,
    DateTimeOffset ReceivedAt,
    decimal Price,
    decimal Quantity);

/// <summary>A bar the engine still holds: the open one, or a recently closed one that may yet be revised.</summary>
internal sealed record BarSlot(Bucket Bucket, BarAccumulator Values, int Revision, bool IsClosed, HashSet<string> Seen)
{
    public int Revision { get; set; } = Revision;
    public bool IsClosed { get; set; } = IsClosed;

    public MinuteBar ToBar() => new(Bucket, Values.Copy(), Revision, IsClosed);
}

internal readonly record struct ApplyResult(IReadOnlyList<BarChange> Changes, Bucket? AcceptedInto);

/// <summary>
/// One-minute bars for one instrument on one feed (plan-00 §7). Trades land in buckets by exchange time; a trade id
/// is counted once; a new bucket closes the previous bar; a trade for a closed bar within the late window revises it
/// (revision + 1), later ones are only counted. Lateness is judged by the trade's receive time, so replaying the log
/// after a restart reaches the same answer.
/// </summary>
internal sealed class MinuteBarEngine(MarketCalendar calendar, TimeSpan lateWindow)
{
    private readonly List<BarSlot> closed = [];
    private BarSlot? open;

    public long LateDropped { get; private set; }

    public IEnumerable<BarSlot> Slots => open is null ? closed : closed.Append(open);

    public ApplyResult Apply(TradeTick trade)
    {
        var bucket = BarBuckets.For(BarIntervals.OneMinute, trade.ExchangeTime, calendar);
        if (open is not null && bucket.Start == open.Bucket.Start)
        {
            return AddTo(open, trade, bucket, BarChangeKind.Updated);
        }

        if (trade.ReceivedAt > bucket.End + lateWindow)
        {
            LateDropped++;
            return new ApplyResult([], null);
        }

        var known = closed.Find(slot => slot.Bucket.Start == bucket.Start);
        if (known is not null)
        {
            return AddTo(known, trade, bucket, BarChangeKind.Revised);
        }

        if (open is null || bucket.Start > open.Bucket.Start)
        {
            return OpenNew(bucket, trade);
        }

        // A late trade for a minute that had no trades at all: it becomes a closed bar of its own.
        var late = new BarSlot(bucket, new BarAccumulator(), 0, IsClosed: true, []);
        closed.Add(late);
        late.Seen.Add(trade.TradeId);
        late.Values.Apply(trade.Price, trade.Quantity, trade.ExchangeTime);
        return new ApplyResult([new BarChange(BarChangeKind.Closed, late.ToBar())], bucket);
    }

    /// <summary>Closes an open bar nobody traded into once its late window has passed, and forgets settled bars.</summary>
    public IReadOnlyList<BarChange> Expire(DateTimeOffset now)
    {
        var changes = new List<BarChange>();
        if (open is not null && now >= open.Bucket.End + lateWindow)
        {
            changes.Add(Close(open));
            open = null;
        }

        closed.RemoveAll(slot => now > slot.Bucket.End + lateWindow);
        return changes;
    }

    public BarSlot? OpenSlot => open;

    public void Restore(IEnumerable<BarSlot> slots)
    {
        closed.Clear();
        open = null;
        foreach (var slot in slots.OrderBy(slot => slot.Bucket.Start))
        {
            if (slot.IsClosed)
            {
                closed.Add(slot);
            }
            else
            {
                open = slot;
            }
        }
    }

    private static ApplyResult AddTo(BarSlot slot, TradeTick trade, Bucket bucket, BarChangeKind kind)
    {
        if (!slot.Seen.Add(trade.TradeId))
        {
            return new ApplyResult([], null);
        }

        slot.Values.Apply(trade.Price, trade.Quantity, trade.ExchangeTime);
        if (kind == BarChangeKind.Revised)
        {
            slot.Revision++;
        }

        return new ApplyResult([new BarChange(kind, slot.ToBar())], bucket);
    }

    private ApplyResult OpenNew(Bucket bucket, TradeTick trade)
    {
        var changes = new List<BarChange>();
        if (open is not null)
        {
            changes.Add(Close(open));
        }

        open = new BarSlot(bucket, new BarAccumulator(), 0, IsClosed: false, [trade.TradeId]);
        open.Values.Apply(trade.Price, trade.Quantity, trade.ExchangeTime);
        changes.Add(new BarChange(BarChangeKind.Updated, open.ToBar()));
        closed.RemoveAll(slot => trade.ReceivedAt > slot.Bucket.End + lateWindow);
        return new ApplyResult(changes, bucket);
    }

    private BarChange Close(BarSlot slot)
    {
        slot.IsClosed = true;
        closed.Add(slot);
        return new BarChange(BarChangeKind.Closed, slot.ToBar());
    }
}
