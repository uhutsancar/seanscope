using Npgsql;
using NpgsqlTypes;
using Terminal.Contracts.Market;

namespace Terminal.MarketWorker.Bars;

internal sealed record StoredBar(
    DateTimeOffset BucketStart,
    DateOnly SessionDate,
    decimal Open,
    decimal High,
    decimal Low,
    decimal Close,
    decimal Volume,
    int TradeCount,
    int Revision,
    bool IsFinal,
    long Seq)
{
    public BarAccumulator ToAccumulator(DateTimeOffset end) =>
        BarAccumulator.Restore(Open, High, Low, Close, Volume, TradeCount, BucketStart, end.AddTicks(-1));
}

internal sealed record ProviderBarRow(
    DateTimeOffset BucketStart,
    DateOnly SessionDate,
    decimal Open,
    decimal High,
    decimal Low,
    decimal Close,
    decimal Volume,
    int TradeCount,
    bool IsFinal);

/// <summary>market.bars (owned by the MarketRead schema; the worker is its only writer).</summary>
internal sealed class BarRepository(NpgsqlDataSource dataSource)
{
    private const string Returning =
        "RETURNING bucket_start, session_date, open, high, low, close, volume, trade_count, revision, is_final, seq";

    // Open is the first minute's open and close the last minute's close; the rest are plain aggregates.
    private const string Aggregate = """
        (array_agg(open ORDER BY bucket_start))[1] AS open, max(high) AS high, min(low) AS low,
        (array_agg(close ORDER BY bucket_start DESC))[1] AS close, sum(volume) AS volume,
        sum(trade_count)::int AS trade_count, coalesce(max(seq), 0) AS seq, min(session_date) AS session_date
        """;

    private const string MinuteColumns =
        "instrument_id, feed, interval, bucket_start, open, high, low, close, volume, trade_count, revision, source, session_date, is_final, seq, updated_at";

    public async Task<decimal?> LastMinuteCloseAsync(Guid instrumentId, string feed, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "SELECT close FROM market.bars WHERE instrument_id = $1 AND feed = $2 AND interval = '1m' ORDER BY bucket_start DESC LIMIT 1");
        command.Parameters.Add(new() { Value = instrumentId });
        command.Parameters.Add(new() { Value = feed });
        return await command.ExecuteScalarAsync(cancellationToken) as decimal?;
    }

    /// <summary>The previous session's close, the base for the day's change percentage.</summary>
    public async Task<decimal?> PreviousSessionCloseAsync(Guid instrumentId, string feed, DateOnly today, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "SELECT close FROM market.bars WHERE instrument_id = $1 AND feed = $2 AND interval = '1d' AND session_date < $3 ORDER BY bucket_start DESC LIMIT 1");
        command.Parameters.Add(new() { Value = instrumentId });
        command.Parameters.Add(new() { Value = feed });
        command.Parameters.Add(new() { Value = today });
        return await command.ExecuteScalarAsync(cancellationToken) as decimal?;
    }

    public async Task CopyHistoryAsync(Guid instrumentId, string feed, MarketCalendar calendar, IReadOnlyList<HistoricalBar> bars, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var create = new NpgsqlCommand("CREATE TEMP TABLE bar_import (LIKE market.bars) ON COMMIT DROP", connection, transaction))
        {
            await create.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var importer = await connection.BeginBinaryImportAsync($"COPY bar_import ({MinuteColumns}) FROM STDIN (FORMAT BINARY)", cancellationToken))
        {
            foreach (var bar in bars)
            {
                await WriteHistoryRowAsync(importer, instrumentId, feed, calendar, bar, now, cancellationToken);
            }

            await importer.CompleteAsync(cancellationToken);
        }

        await using (var insert = new NpgsqlCommand("INSERT INTO market.bars SELECT * FROM bar_import ON CONFLICT DO NOTHING", connection, transaction))
        {
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Builds every derived interval from the one-minute history in one pass per interval.</summary>
    public async Task RebuildDerivedAsync(Guid instrumentId, string feed, MarketCalendar calendar, DateTimeOffset until, DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (var interval in BarBuckets.Derived)
        {
            var daily = interval == BarIntervals.OneDay;
            // Daily buckets start at the session's local opening time (Postgres applies the zone's DST rules);
            // intraday buckets are UTC-aligned bins. A bucket is final once the history reaches past it.
            var bucket = daily
                ? "((session_date + $5::time) AT TIME ZONE $6::text)"
                : "date_bin($5::interval, bucket_start, TIMESTAMPTZ '2000-01-01 00:00:00+00')";
            var final = daily ? "min(session_date) < $7::date" : "(grouped.bucket + $5::interval) <= $4";
            await using var command = dataSource.CreateCommand($"""
                INSERT INTO market.bars ({MinuteColumns})
                SELECT $1, $2, $3, grouped.bucket,
                       (array_agg(open ORDER BY bucket_start))[1], max(high), min(low),
                       (array_agg(close ORDER BY bucket_start DESC))[1], sum(volume), sum(trade_count)::int,
                       0, '{BarSources.Derived}', min(session_date), {final}, coalesce(max(seq), 0), {(daily ? "$8" : "$6")}
                FROM (SELECT *, {bucket} AS bucket FROM market.bars
                      WHERE instrument_id = $1 AND feed = $2 AND interval = '1m' AND bucket_start < $4) grouped
                GROUP BY grouped.bucket
                ON CONFLICT DO NOTHING
                """);
            command.Parameters.Add(new() { Value = instrumentId });
            command.Parameters.Add(new() { Value = feed });
            command.Parameters.Add(new() { Value = interval });
            command.Parameters.Add(new() { Value = until });
            if (daily)
            {
                command.Parameters.Add(new() { Value = calendar.Open.ToTimeOnly() });
                command.Parameters.Add(new() { Value = calendar.Zone.Id });
                command.Parameters.Add(new() { Value = calendar.SessionDate(until) });
            }
            else
            {
                command.Parameters.Add(new() { Value = BarBuckets.Length(interval) });
            }

            command.Parameters.Add(new() { Value = now });
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    /// <summary>Upserts closed or revised one-minute bars; a row only moves forward in revision, so replays are no-ops.</summary>
    public async Task UpsertMinuteBarsAsync(Guid instrumentId, string feed, IReadOnlyList<(MinuteBar Bar, long Seq)> bars, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (bars.Count == 0)
        {
            return;
        }

        await using var batch = dataSource.CreateBatch();
        foreach (var (bar, seq) in bars)
        {
            var command = new NpgsqlBatchCommand($"""
                INSERT INTO market.bars AS b ({MinuteColumns})
                VALUES ($1, $2, '1m', $3, $4, $5, $6, $7, $8, $9, $10, '{BarSources.Trades}', $11, $12, $13, $14)
                ON CONFLICT (instrument_id, feed, interval, bucket_start) DO UPDATE
                SET open = excluded.open, high = excluded.high, low = excluded.low, close = excluded.close,
                    volume = excluded.volume, trade_count = excluded.trade_count, revision = excluded.revision,
                    is_final = excluded.is_final, seq = excluded.seq, updated_at = excluded.updated_at
                WHERE excluded.revision > b.revision AND b.source <> '{BarSources.Provider}'
                """);
            object[] values =
            [
                instrumentId, feed, bar.Bucket.Start, bar.Values.Open, bar.Values.High, bar.Values.Low, bar.Values.Close,
                bar.Values.Volume, bar.Values.TradeCount, bar.Revision, bar.Bucket.SessionDate, bar.IsFinal, seq, now,
            ];
            foreach (var value in values)
            {
                command.Parameters.Add(new NpgsqlParameter { Value = value });
            }

            batch.BatchCommands.Add(command);
        }

        await batch.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// A provider bar replaces whatever is stored for its bucket, trade-built or older provider data,
    /// without adding to it; replacing bumps the revision. Trade upserts never overwrite a provider row.
    /// </summary>
    public async Task<IReadOnlyList<StoredBar>> UpsertProviderBarsAsync(
        Guid instrumentId,
        string feed,
        string interval,
        IReadOnlyList<ProviderBarRow> bars,
        long seq,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var stored = new List<StoredBar>(bars.Count);
        if (bars.Count == 0)
        {
            return stored;
        }

        await using var batch = dataSource.CreateBatch();
        foreach (var bar in bars)
        {
            var command = new NpgsqlBatchCommand($"""
                INSERT INTO market.bars AS b ({MinuteColumns})
                VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, 0, '{BarSources.Provider}', $11, $12, $13, $14)
                ON CONFLICT (instrument_id, feed, interval, bucket_start) DO UPDATE
                SET open = excluded.open, high = excluded.high, low = excluded.low, close = excluded.close,
                    volume = excluded.volume, trade_count = excluded.trade_count, source = excluded.source,
                    revision = b.revision + 1, is_final = excluded.is_final, seq = excluded.seq, updated_at = excluded.updated_at
                WHERE b.source <> excluded.source
                   OR (b.open, b.high, b.low, b.close, b.volume, b.trade_count, b.is_final)
                      IS DISTINCT FROM (excluded.open, excluded.high, excluded.low, excluded.close, excluded.volume, excluded.trade_count, excluded.is_final)
                {Returning}
                """);
            object[] values =
            [
                instrumentId, feed, interval, bar.BucketStart, bar.Open, bar.High, bar.Low, bar.Close, bar.Volume,
                bar.TradeCount, bar.SessionDate, bar.IsFinal, seq, now,
            ];
            foreach (var value in values)
            {
                command.Parameters.Add(new NpgsqlParameter { Value = value });
            }

            batch.BatchCommands.Add(command);
        }

        await using var reader = await batch.ExecuteReaderAsync(cancellationToken);
        do
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                stored.Add(ReadRow(reader));
            }
        }
        while (await reader.NextResultAsync(cancellationToken));

        return stored;
    }

    /// <summary>Re-aggregates every intraday derived bucket that overlaps [from, to) after a history load.</summary>
    public async Task RecomputeDerivedRangeAsync(Guid instrumentId, string feed, string interval, DateTimeOffset from, DateTimeOffset to, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand($"""
            INSERT INTO market.bars AS b ({MinuteColumns})
            SELECT $1, $2, $3, grouped.bucket,
                   (array_agg(open ORDER BY bucket_start))[1], max(high), min(low),
                   (array_agg(close ORDER BY bucket_start DESC))[1], sum(volume), sum(trade_count)::int,
                   0, '{BarSources.Derived}', min(session_date), (grouped.bucket + $4::interval) <= $7, coalesce(max(seq), 0), $7
            FROM (SELECT *, date_bin($4::interval, bucket_start, TIMESTAMPTZ '2000-01-01 00:00:00+00') AS bucket FROM market.bars
                  WHERE instrument_id = $1 AND feed = $2 AND interval = '1m'
                    AND bucket_start >= date_bin($4::interval, $5, TIMESTAMPTZ '2000-01-01 00:00:00+00') AND bucket_start < $6) grouped
            GROUP BY grouped.bucket
            ON CONFLICT (instrument_id, feed, interval, bucket_start) DO UPDATE
            SET open = excluded.open, high = excluded.high, low = excluded.low, close = excluded.close,
                volume = excluded.volume, trade_count = excluded.trade_count, is_final = excluded.is_final,
                revision = b.revision + CASE WHEN b.is_final THEN 1 ELSE 0 END, seq = excluded.seq, updated_at = excluded.updated_at
            WHERE (b.open, b.high, b.low, b.close, b.volume, b.trade_count)
                  IS DISTINCT FROM (excluded.open, excluded.high, excluded.low, excluded.close, excluded.volume, excluded.trade_count)
            """);
        object[] values = [instrumentId, feed, interval, BarBuckets.Length(interval), from, to, now];
        foreach (var value in values)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        }

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Re-aggregates one derived bucket from its stored minutes and returns the row as it now stands.</summary>
    public async Task<StoredBar?> RecomputeDerivedAsync(
        Guid instrumentId,
        string feed,
        string interval,
        Bucket bucket,
        MarketCalendar calendar,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // A daily bar holds every minute of its session date, including any outside the trading hours, so it reads the
        // whole local calendar day. Either way the bucket_start range keeps the scan on the primary key.
        var (from, to) = interval == BarIntervals.OneDay
            ? (calendar.DayStart(bucket.SessionDate), calendar.DayStart(bucket.SessionDate.AddDays(1)))
            : (bucket.Start, bucket.End);
        await using var command = dataSource.CreateCommand($"""
            WITH agg AS (
              SELECT {Aggregate} FROM market.bars
              WHERE instrument_id = $1 AND feed = $2 AND interval = '1m' AND bucket_start >= $3 AND bucket_start < $4
              HAVING count(*) > 0)
            INSERT INTO market.bars AS b ({MinuteColumns})
            SELECT $1, $2, $5, $6, open, high, low, close, volume, trade_count, 0, '{BarSources.Derived}', session_date, false, seq, $7 FROM agg
            ON CONFLICT (instrument_id, feed, interval, bucket_start) DO UPDATE
            SET open = excluded.open, high = excluded.high, low = excluded.low, close = excluded.close,
                volume = excluded.volume, trade_count = excluded.trade_count, seq = excluded.seq,
                revision = b.revision + CASE WHEN b.is_final THEN 1 ELSE 0 END, updated_at = excluded.updated_at
            WHERE (b.open, b.high, b.low, b.close, b.volume, b.trade_count)
                  IS DISTINCT FROM (excluded.open, excluded.high, excluded.low, excluded.close, excluded.volume, excluded.trade_count)
            {Returning}
            """);
        command.Parameters.Add(new() { Value = instrumentId });
        command.Parameters.Add(new() { Value = feed });
        command.Parameters.Add(new() { Value = from });
        command.Parameters.Add(new() { Value = to });
        command.Parameters.Add(new() { Value = interval });
        command.Parameters.Add(new() { Value = bucket.Start });
        command.Parameters.Add(new() { Value = now });
        return await ReadSingleAsync(command, cancellationToken) ?? await FindAsync(instrumentId, feed, interval, bucket.Start, cancellationToken);
    }

    /// <summary>
    /// Marks every still-open derived bucket before the given start as final and returns those rows. Sweeping
    /// "everything earlier" also settles a bucket left open by a restart or by the end of a backfill.
    /// </summary>
    public async Task<IReadOnlyList<StoredBar>> FinalizeDerivedBeforeAsync(Guid instrumentId, string feed, string interval, DateTimeOffset before, long seq, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand($"""
            UPDATE market.bars SET is_final = true, seq = $5, updated_at = $6
            WHERE instrument_id = $1 AND feed = $2 AND interval = $3 AND bucket_start < $4 AND NOT is_final
            {Returning}
            """);
        object[] values = [instrumentId, feed, interval, before, seq, now];
        foreach (var value in values)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        }

        var rows = new List<StoredBar>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(ReadRow(reader));
        }

        return rows;
    }

    public async Task<StoredBar?> FindAsync(Guid instrumentId, string feed, string interval, DateTimeOffset bucketStart, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "SELECT bucket_start, session_date, open, high, low, close, volume, trade_count, revision, is_final, seq " +
            "FROM market.bars WHERE instrument_id = $1 AND feed = $2 AND interval = $3 AND bucket_start = $4");
        object[] values = [instrumentId, feed, interval, bucketStart];
        foreach (var value in values)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        }

        return await ReadSingleAsync(command, cancellationToken);
    }

    private static async Task<StoredBar?> ReadSingleAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadRow(reader) : null;
    }

    private static StoredBar ReadRow(NpgsqlDataReader reader) =>
        new(
            reader.GetFieldValue<DateTimeOffset>(0),
            reader.GetFieldValue<DateOnly>(1),
            reader.GetDecimal(2),
            reader.GetDecimal(3),
            reader.GetDecimal(4),
            reader.GetDecimal(5),
            reader.GetDecimal(6),
            reader.GetInt32(7),
            reader.GetInt32(8),
            reader.GetBoolean(9),
            reader.GetInt64(10));

    private static async Task WriteHistoryRowAsync(
        NpgsqlBinaryImporter importer,
        Guid instrumentId,
        string feed,
        MarketCalendar calendar,
        HistoricalBar bar,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await importer.StartRowAsync(cancellationToken);
        await importer.WriteAsync(instrumentId, NpgsqlDbType.Uuid, cancellationToken);
        await importer.WriteAsync(feed, NpgsqlDbType.Varchar, cancellationToken);
        await importer.WriteAsync(BarIntervals.OneMinute, NpgsqlDbType.Varchar, cancellationToken);
        await importer.WriteAsync(bar.BucketStart, NpgsqlDbType.TimestampTz, cancellationToken);
        foreach (var price in new[] { bar.Open, bar.High, bar.Low, bar.Close, bar.Volume })
        {
            await importer.WriteAsync(price, NpgsqlDbType.Numeric, cancellationToken);
        }

        await importer.WriteAsync(bar.TradeCount, NpgsqlDbType.Integer, cancellationToken);
        await importer.WriteAsync(0, NpgsqlDbType.Integer, cancellationToken);
        await importer.WriteAsync(BarSources.History, NpgsqlDbType.Varchar, cancellationToken);
        await importer.WriteAsync(calendar.SessionDate(bar.BucketStart), NpgsqlDbType.Date, cancellationToken);
        await importer.WriteAsync(true, NpgsqlDbType.Boolean, cancellationToken);
        await importer.WriteAsync(0L, NpgsqlDbType.Bigint, cancellationToken);
        await importer.WriteAsync(now, NpgsqlDbType.TimestampTz, cancellationToken);
    }
}
