using Microsoft.Extensions.Options;
using Terminal.Contracts.Market;
using Terminal.MarketWorker.Kafka;

namespace Terminal.MarketWorker.Bars;

/// <summary>
/// Makes one instrument's pending bar changes durable and visible, in this order: closed or revised minutes to
/// PostgreSQL, derived buckets recomputed from them, recovery state to Redis, then events to market.bars.v1.
/// Offsets are committed by the caller only after this returns.
/// </summary>
internal sealed class BarFlusher(BarRepository repository, BarStateCache cache, MarketProducer producer, IOptions<BarBuilderOptions> options)
{
    private const string OpenThrottleKey = "open";

    public async Task FlushAsync(InstrumentBars bars, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var events = new List<BarEvent>();
        var settled = bars.Pending.Where(change => change.Kind != BarChangeKind.Updated).ToList();
        var stamped = settled.Select(change => (change.Bar, Seq: bars.NextSeq(now))).ToList();
        await repository.UpsertMinuteBarsAsync(bars.InstrumentId, bars.Feed, stamped, now, cancellationToken);
        for (var i = 0; i < settled.Count; i++)
        {
            var (bar, seq) = stamped[i];
            var type = settled[i].Kind == BarChangeKind.Revised ? MarketEventType.BarRevised : MarketEventType.Bar;
            events.Add(bars.ToEvent(BarIntervals.OneMinute, bar.Bucket, bar.Values, bar.Revision, true, type, BarSources.Trades, seq, now));
        }

        await RecomputeDerivedAsync(bars, settled, events, now, cancellationToken);
        await RollOverDerivedAsync(bars, events, now, cancellationToken);
        bars.OpenDirty |= bars.Pending.Exists(change => change.Kind == BarChangeKind.Updated);
        AddOpenEvents(bars, events, now);

        await cache.SaveAsync(bars.Feed, bars.InstrumentId, bars.Engine.Slots, bars.LastSeq, bars.NewlySeen);
        await Task.WhenAll(events.Select(cache.SetOpenBarAsync));
        await producer.PublishBarsAsync(events, cancellationToken);
        bars.Pending.Clear();
        bars.NewlySeen.Clear();
    }

    private async Task RecomputeDerivedAsync(InstrumentBars bars, List<BarChange> settled, List<BarEvent> events, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var affected = settled
            .SelectMany(change => BarBuckets.DerivedFor(bars.Feed).Select(interval =>
                (Interval: interval, Bucket: BarBuckets.For(interval, change.Bar.Bucket.Start, bars.Calendar), Revised: change.Kind == BarChangeKind.Revised)))
            .GroupBy(item => (item.Interval, item.Bucket.Start))
            .Select(group => (group.First().Interval, group.First().Bucket, Revised: group.Any(item => item.Revised)));
        foreach (var (interval, bucket, revised) in affected)
        {
            var stored = await repository.RecomputeDerivedAsync(bars.InstrumentId, bars.Feed, interval, bucket, bars.Calendar, now, cancellationToken);
            if (!bars.TryGetDerived(interval, out var current, out _) || current.Start == bucket.Start)
            {
                bars.RememberDerived(interval, bucket, stored);
            }

            if (revised && stored is { IsFinal: true })
            {
                events.Add(FromStored(bars, interval, bucket, stored, MarketEventType.BarRevised, bars.NextSeq(now), now));
            }
        }
    }

    /// <summary>A derived bucket is final once the open minute has moved past it, or its late window has expired.</summary>
    private async Task RollOverDerivedAsync(InstrumentBars bars, List<BarEvent> events, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var open = bars.Engine.OpenSlot;
        foreach (var interval in BarBuckets.DerivedFor(bars.Feed))
        {
            var known = bars.TryGetDerived(interval, out var remembered, out _);
            var target = open is null ? (Bucket?)null : BarBuckets.For(interval, open.Bucket.Start, bars.Calendar);
            DateTimeOffset? settleBefore = target switch
            {
                { } next when !known || next.Start != remembered.Start => next.Start,
                null when known && now >= remembered.End + options.Value.LateWindow => remembered.End,
                _ => null,
            };
            if (settleBefore is not { } before)
            {
                continue;
            }

            var finalSeq = bars.NextSeq(now);
            foreach (var stored in await repository.FinalizeDerivedBeforeAsync(bars.InstrumentId, bars.Feed, interval, before, finalSeq, now, cancellationToken))
            {
                var bucket = BarBuckets.For(interval, stored.BucketStart, bars.Calendar);
                events.Add(FromStored(bars, interval, bucket, stored, MarketEventType.Bar, finalSeq, now));
            }

            bars.ForgetDerived(interval);
            if (target is { } current)
            {
                bars.RememberDerived(interval, current, await repository.FindAsync(bars.InstrumentId, bars.Feed, interval, current.Start, cancellationToken));
            }
        }
    }

    private void AddOpenEvents(InstrumentBars bars, List<BarEvent> events, DateTimeOffset now)
    {
        var open = bars.Engine.OpenSlot;
        if (!bars.OpenDirty || open is null || !bars.ShouldPublishOpen(OpenThrottleKey, now, options.Value.OpenBarPublishInterval))
        {
            return;
        }

        var minute = open.ToBar();
        events.Add(bars.ToEvent(BarIntervals.OneMinute, minute.Bucket, minute.Values, minute.Revision, false, MarketEventType.Bar, BarSources.Trades, bars.NextSeq(now), now));
        foreach (var interval in BarBuckets.DerivedFor(bars.Feed))
        {
            var bucket = BarBuckets.For(interval, minute.Bucket.Start, bars.Calendar);
            var values = bars.MergeOpen(interval, bucket, minute);
            events.Add(bars.ToEvent(interval, bucket, values, 0, false, MarketEventType.Bar, BarSources.Derived, bars.NextSeq(now), now));
        }

        bars.MarkOpenPublished(OpenThrottleKey, now);
        bars.OpenDirty = false;
    }

    private static BarEvent FromStored(InstrumentBars bars, string interval, Bucket bucket, StoredBar stored, MarketEventType type, long seq, DateTimeOffset now) =>
        bars.ToEvent(
            interval,
            bucket,
            BarAccumulator.Restore(stored.Open, stored.High, stored.Low, stored.Close, stored.Volume, stored.TradeCount, bucket.Start, bucket.End),
            stored.Revision,
            stored.IsFinal,
            type,
            BarSources.Derived,
            seq,
            now);
}
