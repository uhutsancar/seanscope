using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Terminal.Contracts.Market;
using Terminal.IntegrationTests.Infrastructure;
using Terminal.Modules.PaperTrading;
using Terminal.Modules.PaperTrading.Data;
using Terminal.Modules.PaperTrading.Messaging;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>plan-06 §5 tests 2–4: each pauses a container of its own stack and checks the defined behaviour and recovery.</summary>
[CollectionDefinition(nameof(ChaosTests), DisableParallelization = true)]
public sealed class OutageTestsRunAlone;

/// <summary>Runs alone: paused containers and accelerated workers must not slow other classes' timing-sensitive tests.</summary>
[Collection(nameof(ChaosTests))]
public sealed class ChaosTests
{
    private const int KafkaOutageOrders = 50;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(200);
    private static readonly Dictionary<string, string?> Settings = new(StringComparer.Ordinal)
    {
        ["RateLimiting:Orders:PermitsPerMinute"] = "200",
        ["Alerts:Engine:Enabled"] = "false",
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Postgres_outage_answers_503_and_a_retry_with_the_same_key_creates_one_order()
    {
        await using var stack = await ChaosStack.StartAsync(Settings);
        using var user = await stack.CreateUserAsync(Ct);
        var instrument = await InstrumentAsync(stack, "BIST:THYAO");
        var body = PaperKit.Limit(instrument, "buy", 1, 100m);
        var committedKey = Guid.NewGuid();
        // Committed just before the outage, its response lost on the way back.
        await Should.ThrowAsync<Exception>(() => PaperKit.PlaceAsync(user, committedKey, body, Ct, dropResponse: true));

        var key = Guid.NewGuid();
        await stack.Postgres.PauseAsync(Ct);
        using (var refused = await PaperKit.PlaceAsync(user, key, body, Ct))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
            refused.Headers.RetryAfter.ShouldNotBeNull();
            (await refused.ReadProblemAsync(Ct)).Code().ShouldBe("service_unavailable");
        }

        await stack.Postgres.UnpauseAsync(Ct);
        var first = await PlaceUntilAcceptedAsync(user, key, body);
        var again = await PlaceUntilAcceptedAsync(user, key, body);
        var committed = await PlaceUntilAcceptedAsync(user, committedKey, body);

        again.Id.ShouldBe(first.Id);
        committed.Id.ShouldNotBe(first.Id);
        (await ReadAsync(stack, db => db.Orders.CountAsync(o => o.AccountId == user.AccountId, Ct))).ShouldBe(2);
    }

    [Fact]
    public async Task Kafka_outage_keeps_accepting_orders_and_the_outbox_drains_once_it_is_back()
    {
        await using var stack = await ChaosStack.StartAsync(Settings);
        using var user = await stack.CreateUserAsync(Ct);
        var instrument = await InstrumentAsync(stack, "BIST:ASELS");
        await stack.Kafka.PauseAsync(Ct);

        var orderIds = new HashSet<Guid>();
        for (var i = 0; i < KafkaOutageOrders; i++)
        {
            orderIds.Add((await PaperKit.PlaceAcceptedAsync(user, PaperKit.Limit(instrument, "buy", 1, 10m), Ct)).Id);
        }

        (await UnpublishedAsync(stack, user.AccountId)).ShouldBe(KafkaOutageOrders);

        await stack.Kafka.UnpauseAsync(Ct);
        await WaitAsync(async () => await UnpublishedAsync(stack, user.AccountId) == 0);

        var consumer = $"chaos-consumer-{Guid.NewGuid():N}";
        var applied = 0;
        foreach (var message in ReadAccountEvents(stack, user.AccountId, KafkaOutageOrders))
        {
            orderIds.ShouldContain(message.OrderId);
            applied += await ApplyOnceAsync(stack, consumer, message.EventId) ? 1 : 0;
        }

        applied.ShouldBe(KafkaOutageOrders);
    }

    [Fact]
    public async Task Redis_outage_accepts_limit_orders_and_refuses_market_orders_with_no_fresh_quote()
    {
        await using var stack = await ChaosStack.StartAsync(Settings);
        using var user = await stack.CreateUserAsync(Ct);
        var instrument = await InstrumentAsync(stack, "BIST:GARAN");
        await stack.Redis.PauseAsync(Ct);
        try
        {
            using var limit = await PaperKit.PlaceAsync(user, Guid.NewGuid(), PaperKit.Limit(instrument, "buy", 1, 10m), Ct);
            limit.StatusCode.ShouldBe(HttpStatusCode.Created);

            var market = new { instrumentId = instrument.Id, side = "buy", type = "market", tif = "day", quantity = 1m };
            using var refused = await PaperKit.PlaceAsync(user, Guid.NewGuid(), market, Ct);
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await refused.ReadProblemAsync(Ct)).Code().ShouldBe("no_fresh_quote");
        }
        finally
        {
            await stack.Redis.UnpauseAsync(Ct);
        }
    }

    // Right after unpausing, pooled connections may still time out once; the client keeps retrying with the same key.
    private static async Task<OrderResponse> PlaceUntilAcceptedAsync(PaperUser user, Guid key, object body)
    {
        var deadline = DateTimeOffset.UtcNow + Timeout;
        while (true)
        {
            using var response = await PaperKit.PlaceAsync(user, key, body, Ct);
            if (response.StatusCode == HttpStatusCode.Created)
            {
                return (await response.Content.ReadFromJsonAsync<OrderResponse>(Ct))!;
            }

            response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
            DateTimeOffset.UtcNow.ShouldBeLessThan(deadline);
            await Task.Delay(Poll, Ct);
        }
    }

    private static async Task<InstrumentRef> InstrumentAsync(ChaosStack stack, string code)
    {
        await using var scope = stack.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Terminal.Modules.MarketRead.MarketReadDb>();
        return await db.Instruments.AsNoTracking().Where(i => i.Code == code)
            .Select(i => new InstrumentRef(i.Id, i.Code, i.Symbol, i.Market, i.Name, i.Currency)).SingleAsync(Ct);
    }

    private static Task<int> UnpublishedAsync(ChaosStack stack, Guid accountId) =>
        ReadAsync(stack, db => db.Outbox.CountAsync(o => o.AggregateId == accountId && o.PublishedAt == null, Ct));

    private static async Task<T> ReadAsync<T>(ChaosStack stack, Func<PaperDb, Task<T>> query)
    {
        await using var scope = stack.Factory.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<PaperDb>());
    }

    private static Task<bool> ApplyOnceAsync(ChaosStack stack, string consumer, Guid eventId) =>
        ReadAsync(stack, async db => await db.Database.ExecuteSqlAsync(
            $"INSERT INTO paper.inbox (consumer, event_id, processed_at) VALUES ({consumer}, {eventId}, {DateTimeOffset.UtcNow}) ON CONFLICT DO NOTHING",
            Ct) == 1);

    private static List<OrderEventMessage> ReadAccountEvents(ChaosStack stack, Guid accountId, int expected)
    {
        using var consumer = new ConsumerBuilder<string, byte[]>(new ConsumerConfig
        {
            BootstrapServers = stack.KafkaBootstrapServers,
            GroupId = $"chaos-read-{Guid.NewGuid():N}",
            AutoOffsetReset = AutoOffsetReset.Earliest,
        }).Build();
        consumer.Subscribe(PaperTopics.Orders);
        var events = new List<OrderEventMessage>();
        var deadline = DateTimeOffset.UtcNow + Timeout;
        while (events.Count < expected && DateTimeOffset.UtcNow < deadline)
        {
            if (consumer.Consume(Poll) is { } result
                && JsonSerializer.Deserialize<OrderEventMessage>(result.Message.Value, JsonSerializerOptions.Web) is { } message
                && message.AccountId == accountId)
            {
                events.Add(message);
            }
        }

        consumer.Close();
        return events;
    }

    private static async Task WaitAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTimeOffset.UtcNow + Timeout;
        while (!await condition())
        {
            DateTimeOffset.UtcNow.ShouldBeLessThan(deadline, "condition not met in time");
            await Task.Delay(Poll, Ct);
        }
    }
}
