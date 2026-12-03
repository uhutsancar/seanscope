using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace Terminal.Modules.MarketRead.Live;

/// <summary>Limits of /hubs/market, per API instance.</summary>
public sealed class MarketHubOptions
{
    public const string Section = "MarketHub";

    /// <summary>
    /// Open market connections one user may hold on this instance. A browser tab holds one (popouts share their
    /// tab's), so the default leaves room for several tabs while one account cannot open hundreds.
    /// </summary>
    [Range(1, 1_000)]
    public int MaxConnectionsPerUser { get; init; } = 8;

    /// <summary>
    /// Subscribe/Unsubscribe calls a connection may make at once. A watchlist scrolled quickly subscribes and drops
    /// a few dozen rows a second, so this stays well above that.
    /// </summary>
    [Range(1, 100_000)]
    public int CallBurst { get; init; } = 300;

    /// <summary>Calls per second the burst refills at.</summary>
    [Range(1, 10_000)]
    public int CallsPerSecond { get; init; } = 50;
}

/// <summary>Counts each user's open market connections on this instance.</summary>
internal sealed class HubConnectionCounter(IOptions<MarketHubOptions> options)
{
    private readonly ConcurrentDictionary<string, int> open = new(StringComparer.Ordinal);
    private readonly int limit = options.Value.MaxConnectionsPerUser;

    public bool TryAcquire(string userId)
    {
        while (true)
        {
            var current = open.GetValueOrDefault(userId);
            if (current >= limit)
            {
                return false;
            }

            if (current == 0 ? open.TryAdd(userId, 1) : open.TryUpdate(userId, current + 1, current))
            {
                return true;
            }
        }
    }

    public void Release(string userId)
    {
        while (open.TryGetValue(userId, out var current))
        {
            var removed = current <= 1
                ? open.TryRemove(new KeyValuePair<string, int>(userId, current))
                : open.TryUpdate(userId, current - 1, current);
            if (removed)
            {
                return;
            }
        }
    }
}

/// <summary>A token bucket for one connection's hub calls, refilled from the injected clock (no timer per connection).</summary>
internal sealed class HubCallBudget(MarketHubOptions options, TimeProvider time)
{
    private readonly Lock gate = new();
    private double tokens = options.CallBurst;
    private long refilledAt = time.GetTimestamp();

    public bool TryTake()
    {
        lock (gate)
        {
            var now = time.GetTimestamp();
            tokens = Math.Min(options.CallBurst, tokens + (time.GetElapsedTime(refilledAt, now).TotalSeconds * options.CallsPerSecond));
            refilledAt = now;
            if (tokens < 1)
            {
                return false;
            }

            tokens--;
            return true;
        }
    }
}
