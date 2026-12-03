using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.IntegrationTests.Infrastructure;
using Terminal.Modules.Alerts;
using Terminal.Modules.Alerts.Data;
using Terminal.Modules.Alerts.Engine;
using Terminal.Modules.Alerts.Jobs;
using Terminal.Modules.Alerts.Messaging;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>
/// Alert engine, triggers and the alerts hub. Alerts the tests drive by hand use a feed no producer uses, so quotes other tests
/// put on Kafka never touch them; the engine test uses its own feed name the same way.
/// </summary>
public sealed class AlertsTests(ApiFixture api)
{
    private const string IsolatedFeed = "test-alerts";
    private const string SnapshotFeed = "test-alerts-snapshot";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(100);
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private AlertTrigger Trigger => api.Factory.Services.GetRequiredService<AlertTrigger>();

    [Fact]
    public async Task Alerts_are_private_validated_and_limited_to_100_per_user()
    {
        using var owner = await api.CreateSignedInSessionAsync(Ct);
        using var other = await api.CreateSignedInSessionAsync(Ct);
        var instrument = await InstrumentIdAsync("BIST:THYAO");

        using (var bad = await owner.PostAsync("/api/alerts", new { instrumentId = instrument, condition = "sideways", threshold = 10m }, Ct))
        {
            bad.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        var created = await CreateAsync(owner, instrument, 300m);
        created.State.ShouldBe(AlertStates.Armed);
        created.Rearm.ShouldBe(RearmModes.Once);

        (await other.GetJsonAsync<List<AlertResponse>>("/api/alerts", Ct)).ShouldBeEmpty();
        using (var put = await other.PutAsync($"/api/alerts/{created.Id}", new { threshold = 1m }, ifMatch: null, Ct))
        {
            put.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        using (var delete = await other.DeleteAsync($"/api/alerts/{created.Id}", Ct))
        {
            delete.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        using (var disable = await owner.PutAsync($"/api/alerts/{created.Id}", new { state = AlertStates.Disabled }, ifMatch: null, Ct))
        {
            (await disable.Content.ReadFromJsonAsync<AlertResponse>(Ct))!.State.ShouldBe(AlertStates.Disabled);
        }

        for (var i = 1; i < AlertEndpoints.MaxAlertsPerUser; i++)
        {
            await CreateAsync(owner, instrument, 300m + i);
        }

        using var overLimit = await owner.PostAsync("/api/alerts", new { instrumentId = instrument, condition = AlertConditions.CrossesAbove, threshold = 1m }, Ct);
        overLimit.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await overLimit.ReadProblemAsync(Ct)).Code().ShouldBe("validation_failed");

        using var deleted = await owner.DeleteAsync($"/api/alerts/{created.Id}", Ct);
        deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await owner.GetJsonAsync<List<AlertResponse>>("/api/alerts", Ct)).Count.ShouldBe(AlertEndpoints.MaxAlertsPerUser - 1);
    }

    [Fact]
    public async Task The_same_quote_delivered_twice_at_once_writes_one_alert_event()
    {
        var alertId = await InsertAlertAsync(RearmModes.Once, cooldown: 0, lastSide: PriceSides.Below);
        var quoteId = Guid.CreateVersion7(T0);
        using var barrier = new Barrier(2);

        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            barrier.SignalAndWait(Ct);
            return await Trigger.ApplyAsync(alertId, quoteId, 101m, T0, Ct);
        }, Ct)));

        results.ShouldAllBe(state => state!.State == AlertStates.Triggered);
        (await EventCountAsync(alertId)).ShouldBe(1);
        (await ReadAsync(db => db.Outbox.CountAsync(o => o.Id == DeterministicId.From(alertId, quoteId), Ct))).ShouldBe(1);
    }

    [Fact]
    public async Task A_once_alert_fires_on_the_first_crossing_only()
    {
        var alertId = await InsertAlertAsync(RearmModes.Once, cooldown: 0, lastSide: PriceSides.Below);
        await PriceAsync(alertId, 101m, T0);
        await PriceAsync(alertId, 99m, T0.AddMinutes(1));
        var last = await PriceAsync(alertId, 101m, T0.AddMinutes(2));

        last!.State.ShouldBe(AlertStates.Triggered);
        (await EventCountAsync(alertId)).ShouldBe(1);
    }

    [Fact]
    public async Task An_auto_alert_fires_again_only_after_its_cooldown_and_a_crossing_back()
    {
        var alertId = await InsertAlertAsync(RearmModes.Auto, cooldown: 60, lastSide: PriceSides.Below);
        await PriceAsync(alertId, 101m, T0);
        await PriceAsync(alertId, 99m, T0.AddSeconds(10));
        await PriceAsync(alertId, 101m, T0.AddSeconds(20));
        (await EventCountAsync(alertId)).ShouldBe(1, "inside the cooldown");

        (await PriceAsync(alertId, 99m, T0.AddSeconds(90)))!.State.ShouldBe(AlertStates.Armed);
        await PriceAsync(alertId, 101m, T0.AddSeconds(95));
        (await EventCountAsync(alertId)).ShouldBe(2);
    }

    [Fact]
    public async Task The_engine_dead_letters_a_broken_quote_keeps_going_and_notifies_the_owner()
    {
        var cookies = await api.CreateSignedInCookiesAsync(Ct);
        using var session = api.Factory.CreateSession("10.201.0.1", cookies);
        var userId = (await session.GetMeAsync(Ct))!.Id;
        var instrument = Guid.NewGuid();
        var alertId = await InsertAlertAsync(RearmModes.Once, cooldown: 0, lastSide: null, userId, instrument);
        var received = new ConcurrentQueue<AlertNotice>();
        await using var hub = MarketHubClient.Create(api.Factory, cookies, "/hubs/alerts");
        hub.On<AlertNotice>(AlertHub.TriggeredMethod, received.Enqueue);
        await hub.StartAsync(Ct);

        using var producer = new ProducerBuilder<string, byte[]>(new ProducerConfig { BootstrapServers = api.Messaging.KafkaBootstrapServers }).Build();
        // The engine may still be joining its group: repeat the first price until the alert has recorded its side.
        await WaitAsync(async () =>
        {
            await ProduceQuoteAsync(producer, instrument, 99m);
            return await ReadAsync(db => db.Alerts.AnyAsync(a => a.Id == alertId && a.LastSide == PriceSides.Below, Ct));
        });

        var broken = Encoding.UTF8.GetBytes("{\"eventId\": \"not-a-guid\"");
        var position = await producer.ProduceAsync(MarketTopics.Quotes, new Message<string, byte[]> { Key = instrument.ToString(), Value = broken }, Ct);
        await ProduceQuoteAsync(producer, instrument, 101m);

        await WaitAsync(async () => await EventCountAsync(alertId) == 1);
        await WaitAsync(() => Task.FromResult(received.Any(m => m.AlertId == alertId)));
        var dead = ReadDeadLetter(position.TopicPartitionOffset);
        Header(dead, "x-consumer").ShouldBe(AlertTrigger.Consumer);
        Header(dead, "x-source-topic").ShouldBe(MarketTopics.Quotes);
        dead.Message.Value.ShouldBe(broken);
    }

    [Fact]
    public async Task A_snapshot_crossing_the_threshold_fires_the_alert_like_a_quote()
    {
        // A market served by apinoktam has no quotes, only snapshots; an alert on it must still fire.
        var instrument = Guid.NewGuid();
        var alertId = await InsertAlertAsync(RearmModes.Once, cooldown: 0, lastSide: null, instrumentId: instrument, feed: SnapshotFeed);
        using var producer = new ProducerBuilder<string, byte[]>(new ProducerConfig { BootstrapServers = api.Messaging.KafkaBootstrapServers }).Build();
        await WaitAsync(async () =>
        {
            await ProduceSnapshotAsync(producer, instrument, 99m);
            return await ReadAsync(db => db.Alerts.AnyAsync(a => a.Id == alertId && a.LastSide == PriceSides.Below, Ct));
        });

        // Repeated in case a rebalance moved the partition meanwhile; a once alert fires a single time however often.
        await WaitAsync(async () =>
        {
            await ProduceSnapshotAsync(producer, instrument, 101m);
            return await EventCountAsync(alertId) == 1;
        });
        (await ReadAsync(db => db.Alerts.SingleAsync(a => a.Id == alertId, Ct))).State.ShouldBe(AlertStates.Triggered);
        (await EventCountAsync(alertId)).ShouldBe(1);
    }

    [Fact]
    public async Task An_alert_records_the_side_of_the_latest_price_when_it_is_created_or_edited()
    {
        using var owner = await api.CreateSignedInSessionAsync(Ct);
        var instrument = await InstrumentIdAsync("BIST:ASELS");
        await new PaperKit(api).WriteCachedQuoteAsync(instrument, DateTimeOffset.UtcNow, bid: 49.9m, ask: 50m);

        // Far from any price the tests cache, so a quote written by another test in between cannot change the side.
        var created = await CreateAsync(owner, instrument, 1_000_000m);
        created.LastSide.ShouldBe(PriceSides.Below, "a crossing before the engine loads the alert must still fire it");

        using var edited = await owner.PutAsync($"/api/alerts/{created.Id}", new { threshold = 0.0001m }, ifMatch: null, Ct);
        (await edited.Content.ReadFromJsonAsync<AlertResponse>(Ct))!.LastSide.ShouldBe(PriceSides.Above);
    }

    [Fact]
    public async Task Retention_deletes_published_outbox_inbox_and_trigger_rows_older_than_seven_days_only()
    {
        var alertId = await InsertAlertAsync(RearmModes.Once, cooldown: 0, lastSide: null);
        // Long past, so the purge (everything before its cutoff) can only reach the rows this test writes.
        var now = new DateTimeOffset(2001, 1, 10, 0, 0, 0, TimeSpan.Zero);
        var cutoff = now - AlertRetention.Period;
        var (old, recent) = (Guid.NewGuid(), Guid.NewGuid());
        await ReadAsync(db =>
        {
            foreach (var (id, at) in new[] { (old, cutoff.AddMinutes(-1)), (recent, cutoff.AddMinutes(1)) })
            {
                db.Events.Add(new AlertEvent { Id = id, AlertId = alertId, TriggerEventId = id, Price = 1m, TriggeredAt = at });
                db.Outbox.Add(new AlertOutboxMessage { Id = id, AggregateId = alertId, EventType = "RetentionTest", Payload = "{}", CreatedAt = at, PublishedAt = at });
                db.Inbox.Add(new AlertInboxEntry { Consumer = "retention-test", EventId = id, ProcessedAt = at });
            }

            return db.SaveChangesAsync(Ct);
        });

        await ReadAsync(async db =>
        {
            await AlertRetention.PurgeAsync(db, now, Ct);
            return 0;
        });

        Guid[] written = [old, recent];
        (await ReadAsync(db => db.Events.Where(e => written.Contains(e.Id)).Select(e => e.Id).ToListAsync(Ct))).ShouldBe([recent]);
        (await ReadAsync(db => db.Outbox.Where(o => written.Contains(o.Id)).Select(o => o.Id).ToListAsync(Ct))).ShouldBe([recent]);
        (await ReadAsync(db => db.Inbox.Where(i => written.Contains(i.EventId)).Select(i => i.EventId).ToListAsync(Ct))).ShouldBe([recent]);
    }

    private async Task<AlertState?> PriceAsync(Guid alertId, decimal price, DateTimeOffset at) =>
        await Trigger.ApplyAsync(alertId, Guid.CreateVersion7(at), price, at, Ct);

    private static async Task<AlertResponse> CreateAsync(ApiSession session, Guid instrumentId, decimal threshold)
    {
        using var response = await session.PostAsync("/api/alerts", new { instrumentId, condition = AlertConditions.CrossesAbove, threshold }, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<AlertResponse>(Ct))!;
    }

    private async Task<Guid> InsertAlertAsync(string rearm, int cooldown, string? lastSide, Guid? userId = null, Guid? instrumentId = null, string feed = IsolatedFeed)
    {
        var id = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;
        await ReadAsync(db =>
        {
            db.Alerts.Add(new PriceAlert
            {
                Id = id,
                UserId = userId ?? Guid.NewGuid(),
                InstrumentId = instrumentId ?? Guid.NewGuid(),
                Feed = feed,
                Condition = AlertConditions.CrossesAbove,
                Threshold = 100m,
                State = AlertStates.Armed,
                CooldownSeconds = cooldown,
                Rearm = rearm,
                LastSide = lastSide,
                Version = 1,
                CreatedAt = now,
                UpdatedAt = now,
            });
            return db.SaveChangesAsync(Ct);
        });
        return id;
    }

    private Task<int> EventCountAsync(Guid alertId) => ReadAsync(db => db.Events.CountAsync(e => e.AlertId == alertId, Ct));

    private async Task<T> ReadAsync<T>(Func<AlertsDb, Task<T>> query)
    {
        await using var scope = api.Factory.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<AlertsDb>());
    }

    private async Task<Guid> InstrumentIdAsync(string code) =>
        (await new PaperKit(api).InstrumentAsync(code, Ct)).Id;

    private static Task<DeliveryResult<string, byte[]>> ProduceQuoteAsync(IProducer<string, byte[]> producer, Guid instrumentId, decimal mid)
    {
        var quote = PaperKit.Quote(instrumentId, mid - 0.01m, mid + 0.01m, 100m, DateTimeOffset.UtcNow, IsolatedFeed);
        return producer.ProduceAsync(MarketTopics.Quotes, new Message<string, byte[]>
        {
            Key = instrumentId.ToString(),
            Value = JsonSerializer.SerializeToUtf8Bytes(quote, MarketJsonContext.Default.MarketEvent),
        }, Ct);
    }

    private static Task<DeliveryResult<string, byte[]>> ProduceSnapshotAsync(IProducer<string, byte[]> producer, Guid instrumentId, decimal last)
    {
        var now = DateTimeOffset.UtcNow;
        var snapshot = new SnapshotEvent
        {
            EventId = Guid.CreateVersion7(now),
            InstrumentId = instrumentId,
            Source = "test",
            Feed = SnapshotFeed,
            ExchangeTime = now,
            ReceivedAt = now,
            ProviderSequence = now.ToUnixTimeMilliseconds(),
            Price = last,
            CorrelationId = Guid.CreateVersion7(now),
        };
        return producer.ProduceAsync(MarketTopics.Snapshots, new Message<string, byte[]>
        {
            Key = instrumentId.ToString(),
            Value = JsonSerializer.SerializeToUtf8Bytes(snapshot, MarketJsonContext.Default.SnapshotEvent),
        }, Ct);
    }

    private ConsumeResult<string, byte[]> ReadDeadLetter(TopicPartitionOffset source)
    {
        using var consumer = new ConsumerBuilder<string, byte[]>(new ConsumerConfig
        {
            BootstrapServers = api.Messaging.KafkaBootstrapServers,
            GroupId = $"test-dlq-{Guid.NewGuid():N}",
            AutoOffsetReset = AutoOffsetReset.Earliest,
        }).Build();
        consumer.Subscribe(MarketTopics.DeadLetter);
        var deadline = DateTimeOffset.UtcNow + Timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (consumer.Consume(Poll) is { } result
                && Header(result, "x-source-offset") == source.Offset.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
                && Header(result, "x-source-partition") == source.Partition.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))
            {
                return result;
            }
        }

        throw new ShouldAssertException($"no dead letter for {source}");
    }

    private static string? Header(ConsumeResult<string, byte[]> result, string name) =>
        result.Message.Headers.TryGetLastBytes(name, out var bytes) ? Encoding.UTF8.GetString(bytes) : null;

    private static async Task WaitAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTimeOffset.UtcNow + Timeout;
        while (!await condition())
        {
            if (DateTimeOffset.UtcNow > deadline)
            {
                throw new ShouldAssertException("condition not met in time");
            }

            await Task.Delay(Poll, Ct);
        }
    }
}
