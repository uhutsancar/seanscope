extern alias worker;

using Confluent.Kafka;
using Npgsql;
using Shouldly;
using Terminal.Contracts.Market;
using Terminal.IntegrationTests.Infrastructure;
using worker::Terminal.MarketWorker.Bars;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>
/// plan-03 acceptance 3 with the real worker against Kafka, Redis and PostgreSQL containers. The clock runs six
/// times faster, so a synthetic minute passes in ten seconds. One class: the tests share the bar-builder group.
/// </summary>
[CollectionDefinition(nameof(MarketWorkerTests), DisableParallelization = true)]
public sealed class WorkerTestsRunAlone;

/// <summary>Runs alone: the worker floods Kafka at six times real speed and must not compete with other classes.</summary>
[Collection(nameof(MarketWorkerTests))]
public sealed class MarketWorkerTests(ApiFixture api) : IDisposable
{
    private const double Speed = 6;
    private static readonly TimeSpan BarTimeout = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan OffsetsTimeout = TimeSpan.FromSeconds(10);

    private const int LogLinesOnFailure = 40;

    private readonly CapturedLogs logs = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Worker_turns_synthetic_trades_into_minute_bars_in_postgres_and_survives_a_crash_before_commit()
    {
        var time = new AcceleratedTime(Speed);
        var gate = new HoldableCommitGate();
        var first = WorkerHost.Build(api, time, gate, logs);
        await first.StartAsync(Ct);

        // 1. Trades become a closed one-minute bar in PostgreSQL.
        var warm = await WaitForFinalBarAsync(after: DateTimeOffset.MinValue);
        warm.Volume.ShouldBeGreaterThan(0);
        warm.TradeCount.ShouldBeGreaterThan(0);
        warm.Low.ShouldBeLessThanOrEqualTo(Math.Min(warm.Open, warm.Close));
        warm.High.ShouldBeGreaterThanOrEqualTo(Math.Max(warm.Open, warm.Close));

        // 2. From now on nothing is committed. Wait for a minute that was built entirely under the hold.
        gate.Hold();
        var heldFrom = NextMinute(time.GetUtcNow());
        var written = await WaitForFinalBarAsync(after: heldFrom);
        var behind = await UncommittedTradesAsync();
        await first.StopAsync(Ct);
        first.Dispose();
        behind.ShouldBeGreaterThan(0, "the crash must leave trades to replay");

        // 3. A new worker starts from the committed offsets. Reaching a later minute of the same instrument means it
        //    read that partition through the held minute again; the bar keeps one row, its volume and its revision.
        using var second = WorkerHost.Build(api, time, new OpenCommitGate(), logs);
        await second.StartAsync(Ct);
        await WaitForFinalBarAsync(after: written.BucketStart.AddMinutes(2), written.InstrumentId);
        var rows = await ReadBarsAsync(written.InstrumentId, written.BucketStart);
        rows.Count.ShouldBe(1);
        rows[0].Volume.ShouldBe(written.Volume);
        rows[0].TradeCount.ShouldBe(written.TradeCount);
        rows[0].Revision.ShouldBe(written.Revision);
        await second.StopAsync(Ct);
    }

    public void Dispose() => logs.Dispose();

    private static DateTimeOffset NextMinute(DateTimeOffset now) =>
        new DateTimeOffset(now.UtcTicks - (now.UtcTicks % TimeSpan.TicksPerMinute), TimeSpan.Zero).AddMinutes(1);

    private async Task<MinuteRow> WaitForFinalBarAsync(DateTimeOffset after, Guid? instrumentId = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(BarTimeout);
        try
        {
            while (true)
            {
                var found = await FindFinalBarAsync(after, instrumentId, timeout.Token);
                if (found is not null)
                {
                    return found;
                }

                await Task.Delay(Poll, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"No final one-minute bar after {after:O} within {BarTimeout}. Worker log:{Environment.NewLine}"
                + string.Join(Environment.NewLine, logs.Snapshot().TakeLast(LogLinesOnFailure)));
        }
    }

    private async Task<MinuteRow?> FindFinalBarAsync(DateTimeOffset after, Guid? instrumentId, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(api.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"""
            SELECT {Columns} FROM market.bars
            WHERE feed = 'synthetic' AND interval = '1m' AND is_final AND bucket_start >= $1
              AND ($2::uuid IS NULL OR instrument_id = $2)
            ORDER BY bucket_start LIMIT 1
            """, connection);
        command.Parameters.Add(new NpgsqlParameter { Value = after == DateTimeOffset.MinValue ? DateTimeOffset.UnixEpoch : after });
        command.Parameters.Add(new NpgsqlParameter { Value = (object?)instrumentId ?? DBNull.Value, DataTypeName = "uuid" });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    private async Task<List<MinuteRow>> ReadBarsAsync(Guid instrumentId, DateTimeOffset bucketStart)
    {
        await using var connection = new NpgsqlConnection(api.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand($"""
            SELECT {Columns} FROM market.bars
            WHERE feed = 'synthetic' AND interval = '1m' AND instrument_id = $1 AND bucket_start = $2
            """, connection);
        command.Parameters.Add(new NpgsqlParameter { Value = instrumentId });
        command.Parameters.Add(new NpgsqlParameter { Value = bucketStart });
        var rows = new List<MinuteRow>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(Read(reader));
        }

        return rows;
    }

    /// <summary>Trades on the topic that the bar-builder group has not committed yet.</summary>
    private async Task<long> UncommittedTradesAsync()
    {
        var config = new ConsumerConfig { BootstrapServers = api.Messaging.KafkaBootstrapServers, GroupId = BarBuilderService.GroupId };
        using var probe = new ConsumerBuilder<Ignore, Ignore>(config).Build();
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = config.BootstrapServers }).Build();
        var partitions = admin.GetMetadata(MarketTopics.Trades, OffsetsTimeout).Topics[0].Partitions
            .Select(p => new TopicPartition(MarketTopics.Trades, p.PartitionId)).ToList();
        var committed = probe.Committed(partitions, OffsetsTimeout);
        await Task.Yield();
        return committed.Sum(c =>
        {
            var high = probe.QueryWatermarkOffsets(c.TopicPartition, OffsetsTimeout).High.Value;
            return high - Math.Max(c.Offset.Value, 0);
        });
    }

    private const string Columns = "instrument_id, bucket_start, open, high, low, close, volume, trade_count, revision";

    private static MinuteRow Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0),
        reader.GetFieldValue<DateTimeOffset>(1),
        reader.GetDecimal(2),
        reader.GetDecimal(3),
        reader.GetDecimal(4),
        reader.GetDecimal(5),
        reader.GetDecimal(6),
        reader.GetInt32(7),
        reader.GetInt32(8));

    private sealed record MinuteRow(
        Guid InstrumentId,
        DateTimeOffset BucketStart,
        decimal Open,
        decimal High,
        decimal Low,
        decimal Close,
        decimal Volume,
        int TradeCount,
        int Revision);
}
