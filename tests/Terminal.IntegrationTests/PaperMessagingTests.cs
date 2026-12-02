using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Terminal.IntegrationTests.Infrastructure;
using Terminal.Modules.PaperTrading;
using Terminal.Modules.PaperTrading.Data;
using Terminal.Modules.PaperTrading.Messaging;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>plan-04 acceptance 9 and the SignalR half of 13: outbox republish and the per-account channel.</summary>
public sealed class PaperMessagingTests(ApiFixture api)
{
    private static readonly TimeSpan DeliveryTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(100);
    private readonly PaperKit kit = new(api);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_event_republished_after_a_relay_crash_takes_effect_once_behind_the_inbox()
    {
        using var user = await kit.CreateUserAsync(Ct);
        var froto = await kit.InstrumentAsync("BIST:FROTO", Ct);
        var order = await PaperKit.PlaceAcceptedAsync(user, PaperKit.Limit(froto, "buy", 1, 100m), Ct);
        var eventId = await kit.ReadAsync(db => db.Outbox.AsNoTracking()
            .Where(o => o.AggregateId == user.AccountId && o.EventType == OrderEvents.Accepted)
            .Select(o => o.Id).SingleAsync(Ct));
        await WaitPublishedAsync(eventId);

        // The state a crash between "produced" and "marked published" leaves behind.
        await kit.ReadAsync(db => db.Outbox.Where(o => o.Id == eventId).ExecuteUpdateAsync(o => o.SetProperty(x => x.PublishedAt, (DateTimeOffset?)null), Ct));
        await WaitPublishedAsync(eventId);

        var copies = await ReadCopiesAsync(eventId, expected: 2);
        copies.Count.ShouldBe(2);
        copies.ShouldAllBe(copy => copy.OrderId == order.Id);
        var consumer = $"test-consumer-{Guid.NewGuid():N}";
        var applied = 0;
        foreach (var copy in copies)
        {
            applied += await ApplyOnceAsync(consumer, copy.EventId) ? 1 : 0;
        }

        applied.ShouldBe(1);
    }

    [Fact]
    public async Task Account_events_reach_only_the_owner_and_no_client_can_join_another_accounts_group()
    {
        var ownerCookies = await api.CreateSignedInCookiesAsync(Ct);
        var otherCookies = await api.CreateSignedInCookiesAsync(Ct);
        using var ownerSession = api.Factory.CreateSession("10.200.0.1", ownerCookies);
        var owner = new PaperUser(ownerSession, (await ownerSession.GetJsonAsync<AccountResponse>("/api/paper/account", Ct)).Id);
        var ownerEvents = new ConcurrentBag<AccountChanged>();
        var otherEvents = new ConcurrentBag<AccountChanged>();
        await using var ownerHub = MarketHubClient.Create(api.Factory, ownerCookies, "/hubs/account");
        await using var otherHub = MarketHubClient.Create(api.Factory, otherCookies, "/hubs/account");
        ownerHub.On<AccountChanged>("accountChanged", ownerEvents.Add);
        otherHub.On<AccountChanged>("accountChanged", otherEvents.Add);
        await Task.WhenAll(ownerHub.StartAsync(Ct), otherHub.StartAsync(Ct));
        var froto = await kit.InstrumentAsync("BIST:FROTO", Ct);

        // The fan-out joins its consumer group at the latest offset; until then an event can pass unseen, so retry.
        var signalled = await RetryUntilAsync(async () =>
        {
            var order = await PaperKit.PlaceAcceptedAsync(owner, PaperKit.Limit(froto, "buy", 1, 100m), Ct);
            return await WaitAsync(() => ownerEvents.Any(e => e.OrderId == order.Id), TimeSpan.FromSeconds(3));
        });

        signalled.ShouldBeTrue();
        ownerEvents.ShouldAllBe(e => e.EventType == OrderEvents.Accepted);
        otherEvents.ShouldBeEmpty();
        await Should.ThrowAsync<HubException>(() => otherHub.InvokeAsync("JoinGroup", $"acct:{owner.AccountId}", Ct));
        await using var anonymous = MarketHubClient.Create(api.Factory, cookies: null, "/hubs/account");
        (await Should.ThrowAsync<HttpRequestException>(() => anonymous.StartAsync(Ct))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private async Task WaitPublishedAsync(Guid eventId)
    {
        var published = await WaitAsync(
            async () => await kit.ReadAsync(db => db.Outbox.AsNoTracking().AnyAsync(o => o.Id == eventId && o.PublishedAt != null, Ct)),
            DeliveryTimeout);
        published.ShouldBeTrue("the relay never published the outbox row");
    }

    private async Task<List<OrderEventMessage>> ReadCopiesAsync(Guid eventId, int expected)
    {
        var config = new ConsumerConfig
        {
            BootstrapServers = api.Messaging.KafkaBootstrapServers,
            GroupId = $"test-reader-{Guid.NewGuid():N}",
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false,
        };
        using var consumer = new ConsumerBuilder<string, byte[]>(config).Build();
        consumer.Subscribe(PaperTopics.Orders);
        var copies = new List<OrderEventMessage>();
        var deadline = DateTimeOffset.UtcNow + DeliveryTimeout;
        while (copies.Count < expected && DateTimeOffset.UtcNow < deadline)
        {
            if (consumer.Consume(Poll) is { } result
                && JsonSerializer.Deserialize<OrderEventMessage>(result.Message.Value, JsonSerializerOptions.Web) is { } message
                && message.EventId == eventId)
            {
                copies.Add(message);
            }
        }

        consumer.Close();
        return copies;
    }

    private async Task<bool> ApplyOnceAsync(string consumer, Guid eventId)
    {
        await using var scope = kit.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaperDb>();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        var first = await Inbox.TryRecordAsync(db, consumer, eventId, DateTimeOffset.UtcNow, Ct);
        await transaction.CommitAsync(Ct);
        return first;
    }

    private static async Task<bool> RetryUntilAsync(Func<Task<bool>> attempt)
    {
        const int attempts = 10;
        for (var i = 0; i < attempts; i++)
        {
            if (await attempt())
            {
                return true;
            }
        }

        return false;
    }

    private static Task<bool> WaitAsync(Func<bool> condition, TimeSpan timeout) => WaitAsync(() => Task.FromResult(condition()), timeout);

    private static async Task<bool> WaitAsync(Func<Task<bool>> condition, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await condition())
            {
                return true;
            }

            await Task.Delay(Poll, Ct);
        }

        return await condition();
    }
}
