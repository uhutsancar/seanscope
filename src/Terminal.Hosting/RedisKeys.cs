using StackExchange.Redis;

namespace Terminal.Hosting;

/// <summary>plan-03 §3 key layout, shared by the worker (writer) and the API (reader).</summary>
public static class RedisKeys
{
    public static RedisKey Quote(string feed, Guid instrumentId) => $"quote:{feed}:{instrumentId}";

    public static RedisKey OpenBar(string feed, Guid instrumentId, string interval) => $"bar:{feed}:{instrumentId}:{interval}";

    public static RedisKey PreviousClose(string feed, Guid instrumentId) => $"prevclose:{feed}:{instrumentId}";

    public static RedisKey FeedStatus(string feed) => $"feed-status:{feed}";

    public static RedisKey Seen(string feed, Guid instrumentId, DateTimeOffset bucketStart) =>
        $"seen:{feed}:{instrumentId}:{bucketStart.ToUnixTimeSeconds()}";

    public static RedisKey BarBuilderState(string feed, Guid instrumentId) => $"barstate:{feed}:{instrumentId}";

    /// <summary>plan-05 §4: US instruments some API instance streams to a client, scored by when that was last true.</summary>
    public static readonly RedisKey UsDemand = "subs:us";

    /// <summary>The instruments the live stream leader is subscribed to upstream right now.</summary>
    public static RedisKey LiveSymbols(string feed) => $"live-subs:{feed}";
}

/// <summary>Fields of feed-status:{feed}: written by the worker every heartbeat, read by every API instance.</summary>
public static class FeedStatusFields
{
    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(5);

    public const string Status = "status";
    public const string HeartbeatAt = "heartbeatAt";
    public const string OpenMarkets = "openMarkets";

    /// <summary>The provider's own state (ok, failed, circuit_open, disabled, budget_exhausted) and why.</summary>
    public const string Provider = "provider";
    public const string Reason = "reason";
    public const string LastSuccessAt = "lastSuccessAt";
    public const string LastDataAt = "lastDataAt";
    public const string LiveSymbols = "liveSymbols";
    public const string LiveLimit = "liveLimit";
}

/// <summary>
/// Writes a hash only when the incoming sequence is newer than the stored one, atomically (Lua), so a stale
/// or replayed update can never overwrite a fresher value.
/// </summary>
public static class SequencedHash
{
    public const string SeqField = "seq";

    private const string Script = """
        local current = redis.call('HGET', KEYS[1], 'seq')
        if current and tonumber(current) >= tonumber(ARGV[1]) then
          return 0
        end
        redis.call('HSET', KEYS[1], 'seq', ARGV[1], unpack(ARGV, 2))
        return 1
        """;

    /// <summary>Returns true when the value was written, false when a newer or equal sequence was already there.</summary>
    public static async Task<bool> SetIfNewerAsync(IDatabaseAsync database, RedisKey key, long seq, params HashEntry[] fields)
    {
        var arguments = new RedisValue[1 + (fields.Length * 2)];
        arguments[0] = seq;
        for (var i = 0; i < fields.Length; i++)
        {
            arguments[1 + (i * 2)] = fields[i].Name;
            arguments[2 + (i * 2)] = fields[i].Value;
        }

        var written = await database.ScriptEvaluateAsync(Script, [key], arguments);
        return (int)written == 1;
    }
}
