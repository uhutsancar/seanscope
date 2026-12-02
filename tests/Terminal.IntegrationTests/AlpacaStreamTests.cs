extern alias worker;

using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using StackExchange.Redis;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.IntegrationTests.Infrastructure;
using Terminal.Modules.MarketRead.Live;
using worker::Terminal.MarketWorker.Bars;
using worker::Terminal.MarketWorker.Providers.Alpaca;
using Xunit;

namespace Terminal.IntegrationTests;

[CollectionDefinition(LiveProviders.Name, DisableParallelization = true)]
public sealed class LiveProviders
{
    // Stream leadership, subs:us and feed-status:* are shared by every live worker; these tests run alone.
    public const string Name = "LiveProviders";
}

/// <summary>plan-05 acceptance 12 and 13: one stream connection, leader hand-over, the 30-symbol limit, 406 backoff, provider bars.</summary>
[Collection(LiveProviders.Name)]
public sealed class AlpacaStreamTests(ApiFixture api) : IAsyncLifetime
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);
    private static readonly string[] Quote = ["quote"];
    private static readonly Dictionary<string, string?> UsOnly = new() { ["Market:Bist:Provider"] = "synthetic" };
    private FakeProviderServer server = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        server = await FakeProviderServer.StartAsync();
        await Redis().KeyDeleteAsync(RedisKeys.UsDemand);
    }

    public async ValueTask DisposeAsync() => await server.DisposeAsync();

    [Fact]
    public async Task Only_the_leader_connects_and_another_worker_takes_over_when_it_dies()
    {
        var stream = new FakeAlpacaFeed(TimeProvider.System);
        server.Stream = stream.RunAsync;
        var scope = ProviderHost.NewScope();
        var logs = new[] { new CapturedLogs(), new CapturedLogs() };
        using var first = ProviderHost.Build(api, server, scope, logs[0], settings: UsOnly);
        using var second = ProviderHost.Build(api, server, scope, logs[1], settings: UsOnly);
        await Task.WhenAll(first.StartAsync(Ct), second.StartAsync(Ct));

        await Until(() => stream.Authenticated == 1);
        await Task.Delay(TimeSpan.FromSeconds(6), Ct);
        stream.Authenticated.ShouldBe(1);
        stream.MaxActive.ShouldBe(1);

        var leader = logs[0].Snapshot().Any(IsLeaderLine) ? first : second;
        await leader.StopAsync(Ct);
        await Until(() => stream.Authenticated == 2);
        stream.MaxActive.ShouldBe(1);
        (leader == first ? logs[1] : logs[0]).Snapshot().ShouldContain(line => IsLeaderLine(line));
        await (leader == first ? second : first).StopAsync(Ct);
    }

    [Fact]
    public async Task Five_watchers_make_one_upstream_subscription_and_the_31st_symbol_is_reported_as_limited()
    {
        var stream = new FakeAlpacaFeed(TimeProvider.System);
        server.Stream = stream.RunAsync;
        var scope = ProviderHost.NewScope();
        var ids = await UsInstrumentsAsync(31);
        await using var liveApi = LiveApi.Create(api, scope, "synthetic", "alpaca");
        using var host = ProviderHost.Build(api, server, scope, settings: UsOnly);
        await host.StartAsync(Ct);
        await Until(() => stream.Authenticated == 1);

        var aapl = await InstrumentIdAsync("US:AAPL");
        var cookies = await LiveApi.SignInAsync(liveApi, TestUser.CreateUnique(), register: true, Ct);
        var watchers = Enumerable.Range(0, 5).Select(_ => MarketHubClient.Create(liveApi, cookies)).ToList();
        foreach (var watcher in watchers)
        {
            await watcher.StartAsync(Ct);
            await watcher.InvokeAsync<SubscribeResult>("Subscribe", aapl, Quote, null, Ct);
        }

        await Until(() => stream.Subscribed.Contains("AAPL"));
        await Task.Delay(TimeSpan.FromSeconds(5), Ct);
        stream.Actions.Count(a => a.Action == "subscribe" && a.Symbols.Contains("AAPL")).ShouldBe(1);

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await Redis().SortedSetAddAsync(RedisKeys.UsDemand, ids.Select(id => new SortedSetEntry(id.ToString(), now)).ToArray());
        await Until(() => stream.Subscribed.Count == 30);

        // The worker publishes its live set to Redis only after the upstream subscribe went out: wait for it as well.
        HashSet<Guid> live = [];
        await Until(async () =>
        {
            live = (await Redis().SetMembersAsync(RedisKeys.LiveSymbols(Feeds.AlpacaIex))).Select(m => Guid.Parse(m.ToString())).ToHashSet();
            return live.Count == 30;
        });
        var left = ids.Single(id => !live.Contains(id));

        await Until(async () => (await watchers[0].InvokeAsync<SubscribeResult>("Subscribe", left, Quote, null, Ct)).Status == DataStatus.LiveLimit);
        stream.Subscribed.Count.ShouldBe(30);
        foreach (var watcher in watchers)
        {
            await watcher.DisposeAsync();
        }

        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task After_406_the_next_connection_waits_at_least_30_seconds()
    {
        var time = new AcceleratedTime(10);
        var stream = new FakeAlpacaFeed(time, refuseWith406: true);
        server.Stream = stream.RunAsync;
        using var host = ProviderHost.Build(api, server, ProviderHost.NewScope(), time: time, settings: UsOnly);
        await host.StartAsync(Ct);

        await Until(() => stream.Attempts.Count >= 3);
        await host.StopAsync(Ct);
        var attempts = stream.Attempts;
        (attempts[1] - attempts[0]).ShouldBeGreaterThanOrEqualTo(TimeSpan.FromSeconds(30));
        (attempts[2] - attempts[1]).ShouldBeGreaterThanOrEqualTo(TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task The_official_minute_bar_replaces_the_trade_built_one_without_adding_volume()
    {
        using var host = ProviderHost.Build(api, server, ProviderHost.NewScope(), settings: UsOnly);
        var applier = host.Services.GetServices<IHostedService>().OfType<ProviderBarApplier>().Single();
        var repository = host.Services.GetRequiredService<BarRepository>();
        var aapl = await InstrumentIdAsync("US:AAPL");
        var bucket = new DateTimeOffset(2026, 11, 24, 15, 31, 0, TimeSpan.Zero);
        var session = new DateOnly(2026, 11, 24);
        await ProviderHost.ScalarAsync(api.ConnectionString, """
            INSERT INTO market.bars (instrument_id, feed, interval, bucket_start, open, high, low, close, volume, trade_count, revision, source, session_date, is_final, seq, updated_at)
            VALUES ($1, 'alpaca-iex', '1m', $2, 10, 11, 9, 10.5, 100, 5, 0, 'trades', $3, true, 1, now())
            """, aapl, bucket, session);
        var official = new BarEvent
        {
            EventId = Guid.CreateVersion7(), EventType = MarketEventType.Bar, InstrumentId = aapl, Feed = Feeds.AlpacaIex, Interval = BarIntervals.OneMinute,
            BucketStart = bucket, Open = 10, High = 11.2m, Low = 9, Close = 10.6m, Volume = 150, TradeCount = 7, Revision = 0,
            Source = BarSources.ProviderRaw, SessionDate = session, IsFinal = true, Seq = 0,
        };

        await applier.ApplyAsync(official, Ct);
        await applier.ApplyAsync(official, Ct);
        var late = new MinuteBar(new Bucket(bucket, bucket.AddMinutes(1), session), BarAccumulator.Restore(10, 12, 8, 11, 999, 40, bucket, bucket), Revision: 3, IsFinal: true);
        await repository.UpsertMinuteBarsAsync(aapl, Feeds.AlpacaIex, [(late, 99L)], DateTimeOffset.UtcNow, Ct);

        var row = (string)(await ProviderHost.ScalarAsync(api.ConnectionString,
            "SELECT volume::text || '/' || source || '/' || revision FROM market.bars WHERE instrument_id = $1 AND feed = 'alpaca-iex' AND interval = '1m' AND bucket_start = $2",
            aapl, bucket))!;
        row.ShouldBe("150.00000000/provider/1");
    }

    private static bool IsLeaderLine(string line) => line.Contains("this worker is the leader", StringComparison.Ordinal);

    private async Task<Guid> InstrumentIdAsync(string code) =>
        (Guid)(await ProviderHost.ScalarAsync(api.ConnectionString, "SELECT id FROM market.instruments WHERE code = $1", code))!;

    /// <summary>The 20 catalogue US instruments plus made-up ones, all with an alpaca provider symbol.</summary>
    private async Task<List<Guid>> UsInstrumentsAsync(int count)
    {
        for (var i = 1; i <= count; i++)
        {
            await ProviderHost.ScalarAsync(api.ConnectionString, """
                WITH added AS (
                  INSERT INTO market.instruments (id, code, symbol, market, name, currency, reference_price, search_symbol, search_text)
                  VALUES (gen_random_uuid(), 'US:ZT' || $1, 'ZT' || $1, 'US', 'Test ' || $1, 'USD', 10, 'zt' || $1, 'zt' || $1)
                  ON CONFLICT (code) DO NOTHING RETURNING id)
                INSERT INTO market.provider_symbols (instrument_id, provider, symbol) SELECT id, 'alpaca', 'ZT' || $1 FROM added
                """, i.ToString("00", System.Globalization.CultureInfo.InvariantCulture));
        }

        await using var connection = new Npgsql.NpgsqlConnection(api.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT i.id FROM market.instruments i JOIN market.provider_symbols p ON p.instrument_id = i.id AND p.provider = 'alpaca' ORDER BY p.symbol LIMIT $1", connection);
        command.Parameters.Add(new() { Value = count });
        var ids = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }

    private IDatabase Redis() => api.Factory.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();

    private static Task Until(Func<bool> condition) => Until(() => Task.FromResult(condition()));

    private static async Task Until(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (!await condition())
        {
            DateTime.UtcNow.ShouldBeLessThan(deadline, "condition not met in time");
            await Task.Delay(TimeSpan.FromMilliseconds(200), Ct);
        }
    }
}
