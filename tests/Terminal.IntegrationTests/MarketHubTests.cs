using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Terminal.Contracts.Market;
using Terminal.IntegrationTests.Infrastructure;
using Terminal.Modules.MarketRead;
using Terminal.Modules.MarketRead.Live;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>plan-03 acceptance 4 (SignalR) and 1 (no outbound HTTP while connecting and reconnecting).</summary>
public sealed class MarketHubTests(ApiFixture api)
{
    private static readonly TimeSpan DeliveryTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ProduceEvery = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(1);
    private static readonly string[] Quote = [LiveChannels.Quote];
    private static readonly string[] Bar = [LiveChannels.Bar];
    private static readonly string[] Trades = ["trades"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Connection_without_a_session_is_rejected()
    {
        await using var connection = MarketHubClient.Create(api.Factory, cookies: null);

        var error = await Should.ThrowAsync<HttpRequestException>(() => connection.StartAsync(Ct));

        error.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Subscribe_rejects_an_unknown_instrument_and_an_invalid_interval()
    {
        var ids = await InstrumentIdsAsync();
        await using var connection = await ConnectAsync();

        var unknown = await Should.ThrowAsync<HubException>(() =>
            connection.InvokeAsync<SubscribeResult>("Subscribe", Guid.NewGuid(), Quote, null, Ct));
        var badInterval = await Should.ThrowAsync<HubException>(() =>
            connection.InvokeAsync<SubscribeResult>("Subscribe", ids[0], Bar, "7m", Ct));
        var badChannel = await Should.ThrowAsync<HubException>(() =>
            connection.InvokeAsync<SubscribeResult>("Subscribe", ids[0], Trades, null, Ct));

        unknown.Message.ShouldContain("not_found");
        badInterval.Message.ShouldContain("validation_failed");
        badChannel.Message.ShouldContain("validation_failed");
    }

    [Fact]
    public async Task The_61st_subscription_on_one_connection_is_rejected()
    {
        var ids = await InstrumentIdsAsync();
        await using var connection = await ConnectAsync();
        var keys = ids.Select(id => (Id: id, Channel: "quote", Interval: (string?)null))
            .Concat(ids.Select(id => (Id: id, Channel: "bar", Interval: (string?)"1m")))
            .Take(LiveSubscriptions.MaxPerConnection)
            .ToList();
        keys.Count.ShouldBe(LiveSubscriptions.MaxPerConnection);

        foreach (var (id, channel, interval) in keys)
        {
            await connection.InvokeAsync<SubscribeResult>("Subscribe", id, new[] { channel }, interval, Ct);
        }

        var overLimit = await Should.ThrowAsync<HubException>(() =>
            connection.InvokeAsync<SubscribeResult>("Subscribe", ids[0], Bar, "5m", Ct));
        overLimit.Message.ShouldContain("validation_failed");

        // Re-subscribing a key it already holds is not a new subscription.
        await connection.InvokeAsync<SubscribeResult>("Subscribe", keys[0].Id, Quote, null, Ct);
    }

    [Fact]
    public async Task Only_subscribed_connections_receive_an_instruments_quotes_and_nothing_goes_out_over_http()
    {
        var outboundBefore = api.Factory.OutboundHttp.Calls;
        var ids = await InstrumentIdsAsync();
        var watched = ids[^1];
        await using var subscriber = await ConnectAsync();
        await using var leaver = await ConnectAsync();
        await using var bystander = await ConnectAsync();
        var received = Record(subscriber);
        var leaverReceived = Record(leaver);
        var bystanderReceived = Record(bystander);

        await subscriber.InvokeAsync<SubscribeResult>("Subscribe", watched, Quote, null, Ct);
        await leaver.InvokeAsync<SubscribeResult>("Subscribe", watched, Quote, null, Ct);
        await leaver.InvokeAsync("Unsubscribe", watched, Quote, null, Ct);
        await bystander.InvokeAsync<SubscribeResult>("Subscribe", ids[0], Quote, null, Ct);

        await ProduceQuotesUntilAsync(watched, () => received.Any(q => q.InstrumentId == watched));
        await Task.Delay(QuietPeriod, Ct);

        received.ShouldAllBe(q => q.InstrumentId == watched);
        leaverReceived.ShouldNotContain(q => q.InstrumentId == watched);
        bystanderReceived.ShouldNotContain(q => q.InstrumentId == watched);

        // A dropped and re-opened connection resubscribes without any outbound call either.
        await subscriber.StopAsync(Ct);
        await subscriber.StartAsync(Ct);
        await subscriber.InvokeAsync<SubscribeResult>("Subscribe", watched, Quote, null, Ct);
        using var session = api.CreateSession();
        using var ready = await session.GetAsync("/health/ready", Ct);
        ready.StatusCode.ShouldBe(HttpStatusCode.OK);
        api.Factory.OutboundHttp.Calls.ShouldBe(outboundBefore);
    }

    private async Task<HubConnection> ConnectAsync()
    {
        var connection = MarketHubClient.Create(api.Factory, await api.CreateSignedInCookiesAsync(Ct));
        await connection.StartAsync(Ct);
        return connection;
    }

    private static ConcurrentBag<QuoteMessage> Record(HubConnection connection)
    {
        var bag = new ConcurrentBag<QuoteMessage>();
        connection.On<QuoteMessage>(LiveMethods.Quote, bag.Add);
        return bag;
    }

    private async Task<List<Guid>> InstrumentIdsAsync()
    {
        await using var scope = api.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MarketReadDb>();
        return await db.Instruments.AsNoTracking().OrderBy(i => i.Id).Select(i => i.Id).ToListAsync(Ct);
    }

    /// <summary>
    /// The fan-out consumer starts at the latest offset once its partitions are assigned, so a quote produced before
    /// that is never seen: keep producing until the subscriber has one.
    /// </summary>
    private async Task ProduceQuotesUntilAsync(Guid instrumentId, Func<bool> delivered)
    {
        using var producer = new ProducerBuilder<string, byte[]>(
            new ProducerConfig { BootstrapServers = api.Messaging.KafkaBootstrapServers }).Build();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(DeliveryTimeout);
        var sequence = TimeProvider.System.GetUtcNow().ToUnixTimeMilliseconds() * 1000;
        while (!delivered())
        {
            var now = TimeProvider.System.GetUtcNow();
            var eventId = Guid.CreateVersion7(now);
            var quote = new MarketEvent
            {
                EventId = eventId,
                EventType = MarketEventType.Quote,
                InstrumentId = instrumentId,
                Source = "test",
                Feed = Feeds.Synthetic,
                ExchangeTime = now,
                ReceivedAt = now,
                ProviderSequence = ++sequence,
                Price = 100.25m,
                Bid = 100m,
                BidSize = 10,
                Ask = 100.5m,
                AskSize = 10,
                CorrelationId = eventId,
            };
            await producer.ProduceAsync(
                MarketTopics.Quotes,
                new Message<string, byte[]>
                {
                    Key = instrumentId.ToString(),
                    Value = JsonSerializer.SerializeToUtf8Bytes(quote, MarketJsonContext.Default.MarketEvent),
                },
                timeout.Token);
            await Task.Delay(ProduceEvery, timeout.Token);
        }
    }
}
