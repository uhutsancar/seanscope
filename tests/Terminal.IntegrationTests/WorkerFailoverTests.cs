extern alias worker;

using System.Text.Json;
using Confluent.Kafka;
using Npgsql;
using Shouldly;
using Terminal.Contracts.Market;
using Terminal.IntegrationTests.Infrastructure;
using worker::Terminal.MarketWorker.Bars;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>
/// Worker outage and failover. Each test runs its own containers and a worker clock six times faster.
/// The minute that spans the failure is checked against the trades on Kafka themselves: the bar must hold every
/// trade of that minute exactly once.
/// </summary>
[Collection(nameof(ChaosTests))]
public sealed class WorkerFailoverTests : IDisposable
{
    private const double Speed = 6;
    private const int LogLinesOnFailure = 40;
    private static readonly TimeSpan BarTimeout = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan KafkaTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan TopicLookBack = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RedisOutage = TimeSpan.FromSeconds(20);
    private static readonly Dictionary<string, string?> Settings = new(StringComparer.Ordinal) { ["Alerts:Engine:Enabled"] = "false" };

    private readonly CapturedLogs logs = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_bar_builder_dying_mid_minute_hands_its_partitions_over_without_losing_or_doubling_volume()
    {
        await using var stack = await ChaosStack.StartAsync(Settings);
        var time = new AcceleratedTime(Speed);
        var doomedGate = new HoldableCommitGate();
        using var feed = WorkerHost.Build(stack.ConnectionString, stack.Messaging, time, new OpenCommitGate(), logs, WorkerRole.FeedOnly);
        using var survivor = WorkerHost.Build(stack.ConnectionString, stack.Messaging, time, new OpenCommitGate(), logs, WorkerRole.ConsumersOnly);
        var doomed = WorkerHost.Build(stack.ConnectionString, stack.Messaging, time, doomedGate, logs, WorkerRole.ConsumersOnly);
        await Task.WhenAll(feed.StartAsync(Ct), survivor.StartAsync(Ct), doomed.StartAsync(Ct));
        await WaitForFinalBarAsync(stack, after: DateTimeOffset.UnixEpoch);
        await WaitAsync(async () => await GroupMembersAsync(stack) == 2, "both bar builders own partitions");

        // The doomed builder stops committing, keeps building the open minute, then dies without a clean commit.
        var realStart = DateTimeOffset.UtcNow - TopicLookBack;
        doomedGate.Hold();
        var minute = MinuteOf(time.GetUtcNow());
        await Task.Delay(TimeSpan.FromSeconds(3), Ct);
        await doomed.StopAsync(Ct);
        doomed.Dispose();

        await AssertMinuteMatchesTradesAsync(stack, minute, realStart);
        await Task.WhenAll(feed.StopAsync(Ct), survivor.StopAsync(Ct));
    }

    [Fact]
    public async Task Bars_stop_committing_while_redis_is_down_and_resume_without_double_volume()
    {
        await using var stack = await ChaosStack.StartAsync(Settings);
        var time = new AcceleratedTime(Speed);
        using var host = WorkerHost.Build(stack.ConnectionString, stack.Messaging, time, new OpenCommitGate(), logs, WorkerRole.All);
        await host.StartAsync(Ct);
        await WaitForFinalBarAsync(stack, after: DateTimeOffset.UnixEpoch);

        var realStart = DateTimeOffset.UtcNow - TopicLookBack;
        var minute = MinuteOf(time.GetUtcNow());
        await stack.Redis.PauseAsync(Ct);
        await Task.Delay(TimeSpan.FromSeconds(5), Ct);
        var committedDuringOutage = await CommittedAsync(stack);
        await Task.Delay(RedisOutage, Ct);
        (await CommittedAsync(stack)).ShouldBe(committedDuringOutage, "the bar builder must not move its offsets without Redis");
        await stack.Redis.UnpauseAsync(Ct);

        await AssertMinuteMatchesTradesAsync(stack, minute, realStart);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task Bar_state_survives_a_redis_restart_and_a_takeover_without_losing_or_doubling_volume()
    {
        await using var stack = await ChaosStack.StartAsync(Settings, redisOnFixedPort: true);
        var time = new AcceleratedTime(Speed);
        var firstGate = new HoldableCommitGate();
        using var feed = WorkerHost.Build(stack.ConnectionString, stack.Messaging, time, new OpenCommitGate(), logs, WorkerRole.FeedOnly);
        var first = WorkerHost.Build(stack.ConnectionString, stack.Messaging, time, firstGate, logs, WorkerRole.ConsumersOnly);
        await Task.WhenAll(feed.StartAsync(Ct), first.StartAsync(Ct));
        await WaitForFinalBarAsync(stack, after: DateTimeOffset.UnixEpoch);

        // Mid-minute Redis goes down and comes back (a restart, not a pause): the open minute's state must still be there.
        var realStart = DateTimeOffset.UtcNow - TopicLookBack;
        var minute = MinuteOf(time.GetUtcNow());
        await stack.Redis.StopAsync(Ct);
        await stack.Redis.StartAsync(Ct);

        // Then a second builder takes the partitions over and the first dies without a clean commit.
        using var second = WorkerHost.Build(stack.ConnectionString, stack.Messaging, time, new OpenCommitGate(), logs, WorkerRole.ConsumersOnly);
        await second.StartAsync(Ct);
        await WaitAsync(async () => await GroupMembersAsync(stack) == 2, "both bar builders own partitions");
        firstGate.Hold();
        await Task.Delay(TimeSpan.FromSeconds(3), Ct);
        await first.StopAsync(Ct);
        first.Dispose();

        await AssertMinuteMatchesTradesAsync(stack, minute, realStart);
        await Task.WhenAll(feed.StopAsync(Ct), second.StopAsync(Ct));
    }

    [Fact]
    public async Task A_full_redis_holds_bar_commits_back_and_they_resume_without_double_volume_once_memory_frees()
    {
        await using var stack = await ChaosStack.StartAsync(Settings);
        var time = new AcceleratedTime(Speed);
        using var host = WorkerHost.Build(stack.ConnectionString, stack.Messaging, time, new OpenCommitGate(), logs, WorkerRole.All);
        await host.StartAsync(Ct);
        await WaitForFinalBarAsync(stack, after: DateTimeOffset.UnixEpoch);

        // Redis is made full by shrinking maxmemory below what it already holds: with noeviction every write is refused.
        var realStart = DateTimeOffset.UtcNow - TopicLookBack;
        var minute = MinuteOf(time.GetUtcNow());
        await SetRedisMaxMemoryAsync(stack, "1");
        await Task.Delay(TimeSpan.FromSeconds(5), Ct);
        var committedWhileFull = await CommittedAsync(stack);
        await Task.Delay(RedisOutage, Ct);
        (await CommittedAsync(stack)).ShouldBe(committedWhileFull, "the bar builder must not move its offsets while Redis refuses writes");

        await SetRedisMaxMemoryAsync(stack, TestRedis.MaxMemory);
        await AssertMinuteMatchesTradesAsync(stack, minute, realStart);
        await host.StopAsync(Ct);
    }

    public void Dispose() => logs.Dispose();

    private static async Task SetRedisMaxMemoryAsync(ChaosStack stack, string maxMemory)
    {
        var result = await stack.Redis.ExecAsync(["redis-cli", "CONFIG", "SET", "maxmemory", maxMemory], Ct);
        result.Stdout.Trim().ShouldBe("OK", result.Stderr);
    }

    private static DateTimeOffset MinuteOf(DateTimeOffset at) => new(at.UtcTicks - (at.UtcTicks % TimeSpan.TicksPerMinute), TimeSpan.Zero);

    /// <summary>Once two later minutes are final, every bar of <paramref name="minute"/> must equal its trades on Kafka.</summary>
    private async Task AssertMinuteMatchesTradesAsync(ChaosStack stack, DateTimeOffset minute, DateTimeOffset realStart)
    {
        var later = await WaitForFinalBarAsync(stack, after: minute.AddMinutes(2));
        var bars = await BarsAtAsync(stack, minute);
        var trades = ReadTrades(stack, realStart, minute);
        bars.Count.ShouldBeGreaterThan(0);
        foreach (var bar in bars)
        {
            var truth = trades.GetValueOrDefault(bar.InstrumentId);
            (bar.Volume, bar.TradeCount).ShouldBe((truth.Volume, truth.Count), $"instrument {bar.InstrumentId}, minute {minute:O}, checked after {later:O}");
        }
    }

    /// <summary>Synthetic trades of one minute per instrument, each provider trade id counted once.</summary>
    private static Dictionary<Guid, (decimal Volume, int Count)> ReadTrades(ChaosStack stack, DateTimeOffset realStart, DateTimeOffset minute)
    {
        using var consumer = new ConsumerBuilder<string, byte[]>(new ConsumerConfig
        {
            BootstrapServers = stack.KafkaBootstrapServers,
            GroupId = $"truth-{Guid.NewGuid():N}",
            EnableAutoCommit = false,
        }).Build();
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = stack.KafkaBootstrapServers }).Build();
        var partitions = admin.GetMetadata(MarketTopics.Trades, KafkaTimeout).Topics[0].Partitions
            .Select(p => new TopicPartition(MarketTopics.Trades, p.PartitionId)).ToList();
        var starts = consumer.OffsetsForTimes(partitions.Select(p => new TopicPartitionTimestamp(p, new Timestamp(realStart))), KafkaTimeout);
        var ends = partitions.ToDictionary(p => p.Partition.Value, p => consumer.QueryWatermarkOffsets(p, KafkaTimeout).High.Value);
        consumer.Assign(starts.Select(s => new TopicPartitionOffset(s.TopicPartition, s.Offset == Offset.End ? new Offset(ends[s.Partition.Value]) : s.Offset)));

        var seen = new HashSet<(Guid, string)>();
        var totals = new Dictionary<Guid, (decimal Volume, int Count)>();
        var done = new HashSet<int>(starts.Where(s => s.Offset == Offset.End || s.Offset.Value >= ends[s.Partition.Value]).Select(s => s.Partition.Value));
        while (done.Count < partitions.Count && consumer.Consume(KafkaTimeout) is { } result)
        {
            if (result.Offset.Value + 1 >= ends[result.Partition.Value])
            {
                done.Add(result.Partition.Value);
            }

            var trade = JsonSerializer.Deserialize(result.Message.Value, MarketJsonContext.Default.MarketEvent)!;
            if (MinuteOf(trade.ExchangeTime) == minute && seen.Add((trade.InstrumentId, trade.ProviderTradeId!)))
            {
                var total = totals.GetValueOrDefault(trade.InstrumentId);
                totals[trade.InstrumentId] = (total.Volume + trade.Quantity!.Value, total.Count + 1);
            }
        }

        return totals;
    }

    private static async Task<int> GroupMembersAsync(ChaosStack stack)
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = stack.KafkaBootstrapServers }).Build();
        var groups = await admin.DescribeConsumerGroupsAsync([BarBuilderService.GroupId]);
        return groups.ConsumerGroupDescriptions[0].Members.Count(m => m.Assignment.TopicPartitions.Count > 0);
    }

    private static async Task<long> CommittedAsync(ChaosStack stack)
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = stack.KafkaBootstrapServers }).Build();
        var offsets = await admin.ListConsumerGroupOffsetsAsync([new ConsumerGroupTopicPartitions(BarBuilderService.GroupId, null)]);
        return offsets[0].Partitions.Where(p => p.Topic == MarketTopics.Trades).Sum(p => Math.Max(p.Offset.Value, 0));
    }

    private async Task<DateTimeOffset> WaitForFinalBarAsync(ChaosStack stack, DateTimeOffset after)
    {
        DateTimeOffset? found = null;
        await WaitAsync(async () => (found = await FirstFinalBarAsync(stack, after)) is not null, $"a final one-minute bar after {after:O}");
        return found!.Value;
    }

    private async Task WaitAsync(Func<Task<bool>> condition, string what)
    {
        var deadline = DateTimeOffset.UtcNow + BarTimeout;
        while (!await condition())
        {
            if (DateTimeOffset.UtcNow > deadline)
            {
                throw new TimeoutException($"Timed out waiting for {what}. Worker log:{Environment.NewLine}"
                    + string.Join(Environment.NewLine, logs.Snapshot().TakeLast(LogLinesOnFailure)));
            }

            await Task.Delay(Poll, Ct);
        }
    }

    private static async Task<DateTimeOffset?> FirstFinalBarAsync(ChaosStack stack, DateTimeOffset after)
    {
        await using var connection = new NpgsqlConnection(stack.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT min(bucket_start) FROM market.bars WHERE feed = 'synthetic' AND interval = '1m' AND is_final AND bucket_start >= $1",
            connection);
        command.Parameters.Add(new NpgsqlParameter { Value = after });
        return await command.ExecuteScalarAsync(Ct) is DateTime start ? new DateTimeOffset(DateTime.SpecifyKind(start, DateTimeKind.Utc)) : null;
    }

    private static async Task<List<(Guid InstrumentId, decimal Volume, int TradeCount)>> BarsAtAsync(ChaosStack stack, DateTimeOffset minute)
    {
        await using var connection = new NpgsqlConnection(stack.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT instrument_id, volume, trade_count FROM market.bars WHERE feed = 'synthetic' AND interval = '1m' AND bucket_start = $1",
            connection);
        command.Parameters.Add(new NpgsqlParameter { Value = minute });
        var rows = new List<(Guid, decimal, int)>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add((reader.GetGuid(0), reader.GetDecimal(1), reader.GetInt32(2)));
        }

        return rows;
    }
}
