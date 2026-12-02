using Shouldly;
using StackExchange.Redis;
using Terminal.Hosting;
using Terminal.IntegrationTests.Infrastructure;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>plan-03 acceptance 3: the sequence-checked Lua write never lets an older value replace a newer one.</summary>
public sealed class RedisSequenceTests(ApiFixture api)
{
    private const int ConcurrentWriters = 200;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_write_with_an_older_or_equal_seq_does_not_overwrite_the_newer_value()
    {
        await using var redis = await ConnectionMultiplexer.ConnectAsync(api.Messaging.RedisConfiguration);
        var database = redis.GetDatabase();
        RedisKey key = $"test:quote:{Guid.NewGuid():N}";

        (await SequencedHash.SetIfNewerAsync(database, key, 10, new HashEntry("last", "10"))).ShouldBeTrue();
        (await SequencedHash.SetIfNewerAsync(database, key, 5, new HashEntry("last", "5"))).ShouldBeFalse();
        (await SequencedHash.SetIfNewerAsync(database, key, 10, new HashEntry("last", "10-again"))).ShouldBeFalse();

        (await database.HashGetAsync(key, "last")).ToString().ShouldBe("10");
        (await database.HashGetAsync(key, SequencedHash.SeqField)).ToString().ShouldBe("10");
    }

    [Fact]
    public async Task Concurrent_writers_in_any_order_leave_the_highest_seq()
    {
        await using var redis = await ConnectionMultiplexer.ConnectAsync(api.Messaging.RedisConfiguration);
        var database = redis.GetDatabase();
        RedisKey key = $"test:quote:{Guid.NewGuid():N}";
        var order = Enumerable.Range(1, ConcurrentWriters).OrderBy(_ => Random.Shared.Next()).ToList();
        using var start = new Barrier(order.Count);

        await Task.WhenAll(order.Select(seq => Task.Run(async () =>
        {
            start.SignalAndWait(Ct);
            await SequencedHash.SetIfNewerAsync(database, key, seq, new HashEntry("last", seq));
        }, Ct)));

        (await database.HashGetAsync(key, "last")).ToString().ShouldBe(ConcurrentWriters.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}
