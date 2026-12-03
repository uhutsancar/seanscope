using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace Terminal.Modules.MarketRead.Live;

/// <summary>
/// One connection's bounded send queue. When a slow client lets it fill, the oldest price updates are dropped and
/// the client is told to resync (fetch a fresh HTTP snapshot), so a slow reader can never hold back the others.
/// A send that fails is treated the same way: that message is lost, the client resyncs, and the pump keeps going.
/// </summary>
internal sealed partial class LiveConnection
{
    private const int OutboxCapacity = 256;
    private const int InSync = 0;
    private const int Overflowed = 1;
    private const int SendFailed = 2;
    private readonly Channel<Outgoing> outbox;
    private readonly MarketReadMetrics metrics;
    private readonly TimeProvider time;
    private readonly ILogger logger;
    private readonly string connectionId;
    private int resync;
    private bool failing;

    public LiveConnection(string connectionId, IHubContext<MarketHub> hub, MarketReadMetrics metrics, TimeProvider time, ILogger logger)
    {
        this.connectionId = connectionId;
        this.metrics = metrics;
        this.time = time;
        this.logger = logger;
        outbox = Channel.CreateBounded<Outgoing>(
            new BoundedChannelOptions(OutboxCapacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true },
            _ => Interlocked.Exchange(ref resync, Overflowed));
        _ = PumpAsync(hub.Clients.Client(connectionId));
    }

    public HashSet<string> Keys { get; } = [];

    /// <summary>ingestedAtMs is the worker's receive time (Unix ms) of a price update, 0 for anything else.</summary>
    public void Post(string method, object payload, long ingestedAtMs) => outbox.Writer.TryWrite(new Outgoing(method, payload, ingestedAtMs));

    public void Close() => outbox.Writer.TryComplete();

    private async Task PumpAsync(ISingleClientProxy client)
    {
        await foreach (var item in outbox.Reader.ReadAllAsync())
        {
            try
            {
                var reason = Interlocked.Exchange(ref resync, InSync);
                if (reason != InSync)
                {
                    if (reason == Overflowed)
                    {
                        metrics.RecordSlowClient();
                    }

                    await client.SendAsync(LiveMethods.Resync, new ResyncMessage(reason == Overflowed ? "slow-client" : "send-failed"));
                }

                await client.SendAsync(item.Method, item.Payload);
                metrics.RecordSent(time.GetUtcNow().ToUnixTimeMilliseconds(), (item.Payload as QuoteMessage)?.AsOf, item.IngestedAtMs);
                failing = false;
            }
            catch (Exception exception)
            {
                // Without this the pump would end on the first failure and the connection would go quiet for good.
                Interlocked.CompareExchange(ref resync, SendFailed, InSync);
                if (!failing)
                {
                    failing = true;
                    LogSendFailed(logger, connectionId, item.Method, exception);
                }
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Market hub send to {ConnectionId} failed ({Method}); the client will be told to resync")]
    private static partial void LogSendFailed(ILogger logger, string connectionId, string method, Exception exception);

    private readonly record struct Outgoing(string Method, object Payload, long IngestedAtMs);
}

/// <summary>
/// Who listens to what. Group keys are q:{feed}:{id} and b:{feed}:{id}:{interval}; sending goes through
/// each member's own queue. A per-instrument listener count lets the fan-out skip unwatched messages unparsed.
/// </summary>
internal sealed class LiveSubscriptions
{
    public const int MaxPerConnection = 60;

    private readonly ConcurrentDictionary<string, LiveConnection> connections = new();
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, LiveConnection>> groups = new();
    private readonly ConcurrentDictionary<Guid, int> listeners = new();
    private readonly IHubContext<MarketHub> hub;
    private readonly MarketReadMetrics metrics;
    private readonly TimeProvider time;
    private readonly ILogger<LiveSubscriptions> logger;

    public LiveSubscriptions(IHubContext<MarketHub> hub, MarketReadMetrics metrics, TimeProvider time, ILogger<LiveSubscriptions> logger)
    {
        this.hub = hub;
        this.metrics = metrics;
        this.time = time;
        this.logger = logger;
        metrics.ObserveConnections(() => connections.Count);
    }

    /// <summary>False when the connection would exceed its subscription limit; nothing is added then.</summary>
    public bool Add(string connectionId, Guid instrumentId, IReadOnlyCollection<string> keys)
    {
        var connection = connections.GetOrAdd(connectionId, id => new LiveConnection(id, hub, metrics, time, logger));
        lock (connection.Keys)
        {
            var added = keys.Where(key => !connection.Keys.Contains(key)).ToList();
            if (connection.Keys.Count + added.Count > MaxPerConnection)
            {
                return false;
            }

            foreach (var key in added)
            {
                connection.Keys.Add(key);
                groups.GetOrAdd(key, _ => new ConcurrentDictionary<string, LiveConnection>())[connectionId] = connection;
                listeners.AddOrUpdate(instrumentId, 1, (_, count) => count + 1);
            }
        }

        return true;
    }

    public void Remove(string connectionId, Guid instrumentId, IReadOnlyCollection<string> keys)
    {
        if (!connections.TryGetValue(connectionId, out var connection))
        {
            return;
        }

        lock (connection.Keys)
        {
            foreach (var key in keys.Where(connection.Keys.Remove))
            {
                Leave(key, connectionId, instrumentId);
            }
        }
    }

    public void RemoveConnection(string connectionId)
    {
        if (!connections.TryRemove(connectionId, out var connection))
        {
            return;
        }

        lock (connection.Keys)
        {
            foreach (var key in connection.Keys)
            {
                Leave(key, connectionId, InstrumentOf(key));
            }

            connection.Keys.Clear();
        }

        connection.Close();
    }

    public bool IsWatched(Guid instrumentId) => listeners.TryGetValue(instrumentId, out var count) && count > 0;

    public IEnumerable<Guid> WatchedInstruments() => listeners.Where(pair => pair.Value > 0).Select(pair => pair.Key);

    public bool HasMembers(string key) => groups.TryGetValue(key, out var members) && !members.IsEmpty;

    public void Publish(string key, string method, object payload, long ingestedAtMs = 0)
    {
        if (groups.TryGetValue(key, out var members))
        {
            foreach (var member in members.Values)
            {
                member.Post(method, payload, ingestedAtMs);
            }
        }
    }

    public void Broadcast(string method, object payload)
    {
        foreach (var connection in connections.Values)
        {
            connection.Post(method, payload, 0);
        }
    }

    private void Leave(string key, string connectionId, Guid instrumentId)
    {
        if (groups.TryGetValue(key, out var members))
        {
            members.TryRemove(connectionId, out _);
        }

        listeners.AddOrUpdate(instrumentId, 0, (_, count) => Math.Max(0, count - 1));
    }

    private static Guid InstrumentOf(string key) => Guid.Parse(key.Split(':')[2]);
}
