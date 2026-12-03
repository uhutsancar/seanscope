using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Terminal.Contracts.Market;
using Terminal.IntegrationTests.Infrastructure;
using Terminal.Modules.MarketRead;
using Terminal.Modules.MarketRead.MarketData;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>Old 1m bars are deleted in batches; newer 1m bars and every coarser interval stay.</summary>
public sealed class MinuteBarRetentionTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Only_1m_bars_before_the_cutoff_are_deleted_across_several_batches()
    {
        var instrumentId = await InstrumentAsync();
        // A range of its own, long past, so no other test's bars are near it.
        var cutoff = new DateTimeOffset(2017, 6, 1, 0, 0, 0, TimeSpan.Zero);
        var old = MinuteBarRetention.BatchSize + 10;
        await InsertAsync(instrumentId, BarIntervals.OneMinute, cutoff.AddMinutes(-old), count: old, step: TimeSpan.FromMinutes(1));
        await InsertAsync(instrumentId, BarIntervals.OneMinute, cutoff, count: 3, step: TimeSpan.FromMinutes(1));
        await InsertAsync(instrumentId, BarIntervals.FiveMinutes, cutoff.AddDays(-1), count: 3, step: TimeSpan.FromMinutes(5));
        await InsertAsync(instrumentId, BarIntervals.OneDay, cutoff.AddDays(-10), count: 3, step: TimeSpan.FromDays(1));

        await using (var scope = api.Factory.Services.CreateAsyncScope())
        {
            var deleted = await scope.ServiceProvider.GetRequiredService<MinuteBarRetention>().RunOnceAsync(cutoff, Ct);
            deleted.ShouldBeGreaterThanOrEqualTo(old);
        }

        (await CountAsync(instrumentId, BarIntervals.OneMinute, cutoff.AddDays(-30), cutoff)).ShouldBe(0);
        (await CountAsync(instrumentId, BarIntervals.OneMinute, cutoff, cutoff.AddDays(1))).ShouldBe(3);
        (await CountAsync(instrumentId, BarIntervals.FiveMinutes, cutoff.AddDays(-30), cutoff)).ShouldBe(3);
        (await CountAsync(instrumentId, BarIntervals.OneDay, cutoff.AddDays(-30), cutoff)).ShouldBe(3);
    }

    private async Task<Guid> InstrumentAsync()
    {
        await using var scope = api.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MarketReadDb>();
        return await db.Instruments.AsNoTracking().OrderBy(i => i.Id).Select(i => i.Id).Skip(4).FirstAsync(Ct);
    }

    private async Task InsertAsync(Guid instrumentId, string interval, DateTimeOffset first, int count, TimeSpan step)
    {
        await using var connection = new NpgsqlConnection(api.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO market.bars (instrument_id, feed, interval, bucket_start, open, high, low, close, volume, trade_count, revision, source, session_date, is_final, seq, updated_at)
            SELECT $1, $2, $3, b, 10, 10, 10, 10, 100, 5, 0, 'trades', (b AT TIME ZONE 'UTC')::date, true, 1, now()
            FROM generate_series($4::timestamptz, $4::timestamptz + $5::interval * ($6 - 1), $5::interval) AS b
            ON CONFLICT DO NOTHING
            """, connection);
        command.Parameters.Add(new NpgsqlParameter { Value = instrumentId });
        command.Parameters.Add(new NpgsqlParameter { Value = Feeds.Synthetic });
        command.Parameters.Add(new NpgsqlParameter { Value = interval });
        command.Parameters.Add(new NpgsqlParameter { Value = first });
        command.Parameters.Add(new NpgsqlParameter { Value = step });
        command.Parameters.Add(new NpgsqlParameter { Value = count });
        await command.ExecuteNonQueryAsync(Ct);
    }

    private async Task<long> CountAsync(Guid instrumentId, string interval, DateTimeOffset from, DateTimeOffset to)
    {
        await using var connection = new NpgsqlConnection(api.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM market.bars WHERE instrument_id = $1 AND interval = $2 AND bucket_start >= $3 AND bucket_start < $4", connection);
        command.Parameters.Add(new NpgsqlParameter { Value = instrumentId });
        command.Parameters.Add(new NpgsqlParameter { Value = interval });
        command.Parameters.Add(new NpgsqlParameter { Value = from });
        command.Parameters.Add(new NpgsqlParameter { Value = to });
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }
}
