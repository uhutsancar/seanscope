using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.Modules.MarketRead.MarketData;

namespace Terminal.Modules.MarketRead.Live;

/// <summary>
/// plan-05 §4: every 2 s each API instance stamps the US instruments its own clients stream into subs:us (score:
/// the last time it had a watcher). The stream leader subscribes to recently stamped ones and drops a symbol once
/// nobody has stamped it for 60 s, so an instance that dies simply stops stamping.
/// </summary>
internal sealed partial class UsDemandPublisher(
    LiveSubscriptions subscriptions,
    InstrumentDirectory directory,
    MarketFeeds feeds,
    IConnectionMultiplexer redis,
    TimeProvider time,
    ILogger<UsDemandPublisher> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (feeds.For(Markets.Us) != Feeds.AlpacaIex)
        {
            return;
        }

        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            var instruments = await directory.GetAsync(stoppingToken);
            var now = time.GetUtcNow().ToUnixTimeMilliseconds();
            var entries = subscriptions.WatchedInstruments()
                .Where(id => instruments.TryGetValue(id, out var instrument) && instrument.Market == Markets.Us)
                .Select(id => new SortedSetEntry(id.ToString(), now))
                .ToArray();
            if (entries.Length == 0)
            {
                continue;
            }

            try
            {
                await redis.GetDatabase().SortedSetAddAsync(RedisKeys.UsDemand, entries, SortedSetWhen.GreaterThan);
            }
            catch (Exception exception) when (exception is RedisException or RedisTimeoutException)
            {
                LogDemandNotWritten(logger, exception.Message);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "US stream demand not written: {Error}")]
    private static partial void LogDemandNotWritten(ILogger logger, string error);
}
