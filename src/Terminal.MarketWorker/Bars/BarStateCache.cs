using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using Terminal.Contracts.Market;
using Terminal.Hosting;

namespace Terminal.MarketWorker.Bars;

internal sealed record SlotState(
    DateTimeOffset BucketStart,
    decimal Open,
    decimal High,
    decimal Low,
    decimal Close,
    decimal Volume,
    int TradeCount,
    DateTimeOffset FirstTime,
    DateTimeOffset LastTime,
    int Revision,
    bool IsClosed);

internal sealed record EngineState(long LastSeq, IReadOnlyList<SlotState> Slots);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(EngineState))]
internal sealed partial class WorkerJsonContext : JsonSerializerContext;

/// <summary>
/// The bar builder's recovery state in Redis: open and recently closed minutes per instrument, plus the trade ids
/// already counted in each minute (seen:{feed}:{id}:{bucket}). Written before offsets are committed, so a restarted
/// builder that replays the same trades recognises them and never counts volume twice.
/// </summary>
internal sealed class BarStateCache(IConnectionMultiplexer redis, IOptions<BarBuilderOptions> options)
{
    private static readonly TimeSpan SeenMargin = TimeSpan.FromMinutes(5);

    public async Task<(IReadOnlyList<BarSlot> Slots, long LastSeq)> LoadAsync(string feed, Guid instrumentId, MarketCalendar calendar)
    {
        var database = redis.GetDatabase();
        var json = await database.StringGetAsync(RedisKeys.BarBuilderState(feed, instrumentId));
        if (json.IsNullOrEmpty)
        {
            return ([], 0);
        }

        var state = JsonSerializer.Deserialize((string)json!, WorkerJsonContext.Default.EngineState);
        if (state is null)
        {
            return ([], 0);
        }

        var slots = new List<BarSlot>(state.Slots.Count);
        foreach (var slot in state.Slots)
        {
            var seen = await database.SetMembersAsync(RedisKeys.Seen(feed, instrumentId, slot.BucketStart));
            slots.Add(new BarSlot(
                BarBuckets.For(BarIntervals.OneMinute, slot.BucketStart, calendar),
                BarAccumulator.Restore(slot.Open, slot.High, slot.Low, slot.Close, slot.Volume, slot.TradeCount, slot.FirstTime, slot.LastTime),
                slot.Revision,
                slot.IsClosed,
                [.. seen.Select(value => value.ToString())]));
        }

        return (slots, state.LastSeq);
    }

    public async Task SaveAsync(
        string feed,
        Guid instrumentId,
        IEnumerable<BarSlot> slots,
        long lastSeq,
        IReadOnlyList<(DateTimeOffset BucketStart, string TradeId)> newlySeen)
    {
        // One MULTI/EXEC: the seen ids and the slot state land together or not at all. A partial write (seen ids
        // without the state that counted them) would make a replay skip trades the restored bar never contains;
        // Redis refusing a write (OOM under noeviction) aborts the whole transaction instead.
        var transaction = redis.GetDatabase().CreateTransaction();
        var ttl = options.Value.LateWindow + SeenMargin;
        var writes = new List<Task>();
        foreach (var group in newlySeen.GroupBy(entry => entry.BucketStart))
        {
            var key = RedisKeys.Seen(feed, instrumentId, group.Key);
            writes.Add(transaction.SetAddAsync(key, [.. group.Select(entry => (RedisValue)entry.TradeId)]));
            writes.Add(transaction.KeyExpireAsync(key, ttl));
        }

        var state = new EngineState(lastSeq, [.. slots.Select(ToState)]);
        writes.Add(transaction.StringSetAsync(RedisKeys.BarBuilderState(feed, instrumentId), JsonSerializer.Serialize(state, WorkerJsonContext.Default.EngineState)));
        bool applied;
        try
        {
            applied = await transaction.ExecuteAsync();
        }
        finally
        {
            // Observed either way, so an aborted transaction leaves no unobserved task exceptions behind.
            await Task.WhenAll(writes).ContinueWith(static _ => { }, TaskScheduler.Default);
        }

        // An aborted EXEC can come back as false rather than an exception; the caller must not commit offsets then.
        if (!applied)
        {
            throw writes.Select(write => write.Exception?.InnerException).FirstOrDefault(error => error is not null)
                ?? new RedisException($"Bar state for {feed}/{instrumentId} was not written: Redis aborted the transaction.");
        }
    }

    /// <summary>The live view of a bar for the API's last history page; an older sequence never replaces a newer one.</summary>
    public Task SetOpenBarAsync(BarEvent bar) =>
        SequencedHash.SetIfNewerAsync(
            redis.GetDatabase(),
            RedisKeys.OpenBar(bar.Feed, bar.InstrumentId, bar.Interval),
            bar.Seq,
            new HashEntry("json", JsonSerializer.Serialize(bar, MarketJsonContext.Default.BarEvent)));

    private static SlotState ToState(BarSlot slot) => new(
        slot.Bucket.Start,
        slot.Values.Open,
        slot.Values.High,
        slot.Values.Low,
        slot.Values.Close,
        slot.Values.Volume,
        slot.Values.TradeCount,
        slot.Values.FirstTime,
        slot.Values.LastTime,
        slot.Revision,
        slot.IsClosed);
}
