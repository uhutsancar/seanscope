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
        var database = redis.GetDatabase();
        var ttl = options.Value.LateWindow + SeenMargin;
        var writes = new List<Task>();
        foreach (var group in newlySeen.GroupBy(entry => entry.BucketStart))
        {
            var key = RedisKeys.Seen(feed, instrumentId, group.Key);
            writes.Add(database.SetAddAsync(key, [.. group.Select(entry => (RedisValue)entry.TradeId)]));
            writes.Add(database.KeyExpireAsync(key, ttl));
        }

        var state = new EngineState(lastSeq, [.. slots.Select(ToState)]);
        writes.Add(database.StringSetAsync(RedisKeys.BarBuilderState(feed, instrumentId), JsonSerializer.Serialize(state, WorkerJsonContext.Default.EngineState)));
        await Task.WhenAll(writes);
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
