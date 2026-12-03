using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Terminal.Contracts.Market;
using Terminal.IntegrationTests.Infrastructure;
using Terminal.Modules.MarketRead;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>Settled history pages are cached (memory and browser); pages that can still change are never stored.</summary>
public sealed class BarCacheTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_settled_history_page_is_cached_and_identical_to_the_uncached_answer()
    {
        var instrumentId = await InstrumentAsync(index: 2);
        // A minute long past, far from anything other tests write.
        var minute = new DateTimeOffset(2019, 3, 4, 10, 0, 0, TimeSpan.Zero);
        await InsertBarsAsync(instrumentId, minute, count: 3, close: 10m);
        using var session = await api.CreateSignedInSessionAsync(Ct);
        var path = Page(instrumentId, before: minute.AddMinutes(3));

        using var first = await session.GetAsync(path, Ct);
        var uncached = await first.Content.ReadAsStringAsync(Ct);
        using var second = await session.GetAsync(path, Ct);
        var cached = await second.Content.ReadAsStringAsync(Ct);

        ShouldBeSettled(first);
        ShouldBeSettled(second);
        cached.ShouldBe(uncached);
        uncached.ShouldContain("\"close\":\"10");
    }

    [Fact]
    public async Task A_page_inside_the_correction_window_is_not_stored_and_shows_a_corrected_bar()
    {
        var instrumentId = await InstrumentAsync(index: 3);
        var now = TimeProvider.System.GetUtcNow();
        var minute = new DateTimeOffset(now.UtcTicks - (now.UtcTicks % TimeSpan.TicksPerMinute), TimeSpan.Zero).AddMinutes(-1);
        await InsertBarsAsync(instrumentId, minute, count: 1, close: 20m);
        using var session = await api.CreateSignedInSessionAsync(Ct);
        var path = Page(instrumentId, before: minute.AddMinutes(1));

        using var before = await session.GetAsync(path, Ct);
        (await before.Content.ReadAsStringAsync(Ct)).ShouldContain("\"close\":\"20");
        await ReviseCloseAsync(instrumentId, minute, close: 21m);
        using var after = await session.GetAsync(path, Ct);

        before.Headers.CacheControl!.NoStore.ShouldBeTrue();
        after.Headers.CacheControl!.NoStore.ShouldBeTrue();
        (await after.Content.ReadAsStringAsync(Ct)).ShouldContain("\"close\":\"21");

        using var newest = await session.GetAsync($"/api/bars?instrumentId={instrumentId}&interval=1m&limit=5", Ct);
        newest.Headers.CacheControl!.NoStore.ShouldBeTrue();
    }

    [Fact]
    public async Task Bar_pages_are_compressed_for_clients_that_accept_it()
    {
        var instrumentId = await InstrumentAsync(index: 2);
        using var session = await api.CreateSignedInSessionAsync(Ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, Page(instrumentId, before: new DateTimeOffset(2019, 3, 4, 10, 3, 0, TimeSpan.Zero)));
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));

        using var response = await session.SendAsync(request, Ct);

        response.Content.Headers.ContentEncoding.ShouldContain("gzip");
    }

    [Theory]
    [InlineData("99999999999999")]
    [InlineData("-99999999999999")]
    [InlineData("253402300799")] // 9999-12-31: representable, but the settled check would overflow past it
    [InlineData("4102444800")] // 2100-01-01: no bar can have started yet
    public async Task A_cursor_outside_the_representable_range_or_in_the_future_is_a_validation_error(string before)
    {
        var instrumentId = await InstrumentAsync(index: 2);
        using var session = await api.CreateSignedInSessionAsync(Ct);

        using var response = await session.GetAsync($"/api/bars?instrumentId={instrumentId}&interval=1m&before={before}", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync(Ct)).ShouldContain("validation_failed");
    }

    private static void ShouldBeSettled(HttpResponseMessage response)
    {
        var cacheControl = response.Headers.CacheControl.ShouldNotBeNull();
        cacheControl.Private.ShouldBeTrue();
        cacheControl.MaxAge.ShouldBe(TimeSpan.FromDays(1));
    }

    private static string Page(Guid instrumentId, DateTimeOffset before) =>
        $"/api/bars?instrumentId={instrumentId}&interval=1m&limit=50&before={before.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}";

    private async Task<Guid> InstrumentAsync(int index)
    {
        await using var scope = api.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MarketReadDb>();
        return await db.Instruments.AsNoTracking().OrderBy(i => i.Id).Select(i => i.Id).Skip(index).FirstAsync(Ct);
    }

    private async Task InsertBarsAsync(Guid instrumentId, DateTimeOffset first, int count, decimal close)
    {
        await using var connection = new NpgsqlConnection(api.ConnectionString);
        await connection.OpenAsync(Ct);
        for (var i = 0; i < count; i++)
        {
            var bucket = first.AddMinutes(i);
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO market.bars (instrument_id, feed, interval, bucket_start, open, high, low, close, volume, trade_count, revision, source, session_date, is_final, seq, updated_at)
                VALUES ($1, $2, '1m', $3, $4, $4, $4, $4, 100, 5, 0, 'trades', $5, true, 1, now())
                ON CONFLICT DO NOTHING
                """, connection);
            command.Parameters.Add(new NpgsqlParameter { Value = instrumentId });
            command.Parameters.Add(new NpgsqlParameter { Value = Feeds.Synthetic });
            command.Parameters.Add(new NpgsqlParameter { Value = bucket });
            command.Parameters.Add(new NpgsqlParameter { Value = close });
            command.Parameters.Add(new NpgsqlParameter { Value = DateOnly.FromDateTime(bucket.UtcDateTime) });
            await command.ExecuteNonQueryAsync(Ct);
        }
    }

    private async Task ReviseCloseAsync(Guid instrumentId, DateTimeOffset bucket, decimal close)
    {
        await using var connection = new NpgsqlConnection(api.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "UPDATE market.bars SET close = $1, revision = revision + 1, seq = seq + 1 WHERE instrument_id = $2 AND feed = $3 AND interval = '1m' AND bucket_start = $4",
            connection);
        command.Parameters.Add(new NpgsqlParameter { Value = close });
        command.Parameters.Add(new NpgsqlParameter { Value = instrumentId });
        command.Parameters.Add(new NpgsqlParameter { Value = Feeds.Synthetic });
        command.Parameters.Add(new NpgsqlParameter { Value = bucket });
        (await command.ExecuteNonQueryAsync(Ct)).ShouldBe(1);
    }
}
