extern alias worker;

using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.IntegrationTests.Infrastructure;
using Terminal.Modules.MarketRead;
using Terminal.Modules.MarketRead.Live;
using worker::Terminal.MarketWorker.Kafka;
using worker::Terminal.MarketWorker.Quotes;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>Raw quotes go through the worker's conflation to market.quotes.live.v1 and on to a market hub client.</summary>
public sealed class LiveQuoteTests(ApiFixture api)
{
    private const int WantedQuotes = 5;
    private static readonly TimeSpan DeliveryTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ProduceEvery = TimeSpan.FromMilliseconds(10);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_client_keeps_receiving_conflated_live_quotes_and_their_sequence_never_goes_back()
    {
        var instrumentId = await InstrumentAsync();
        await using var client = MarketHubClient.Create(api.Factory, await api.CreateSignedInCookiesAsync(Ct));
        var received = new ConcurrentQueue<QuoteMessage>();
        client.On<QuoteMessage>(LiveMethods.Quote, quote =>
        {
            if (quote.InstrumentId == instrumentId)
            {
                received.Enqueue(quote);
            }
        });
        await client.StartAsync(Ct);
        await client.InvokeAsync<SubscribeResult>("Subscribe", instrumentId, new[] { LiveChannels.Quote }, null, Ct);

        var conflator = new QuoteConflator();
        using var producer = new MarketProducer(
            Options.Create(new KafkaOptions { BootstrapServers = api.Messaging.KafkaBootstrapServers }),
            conflator,
            NullLogger<MarketProducer>.Instance);
        using var publisher = new LiveQuotePublisher(conflator, producer, TimeProvider.System);
        await publisher.StartAsync(Ct);

        // The fan-out starts at the latest offset once assigned, so raw quotes keep coming until enough have arrived.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(DeliveryTimeout);
        var sequence = TimeProvider.System.GetUtcNow().ToUnixTimeMilliseconds() * 1000;
        var produced = 0;
        while (received.Count < WantedQuotes)
        {
            producer.Enqueue(MarketTopics.Quotes, Quote(instrumentId, ++sequence));
            produced++;
            await Task.Delay(ProduceEvery, timeout.Token);
        }

        await publisher.StopAsync(Ct);

        var sequences = received.Select(quote => quote.Seq).ToList();
        sequences.ShouldBe(sequences.Order().Distinct().ToList(), "sequence numbers only ever increase");
        produced.ShouldBeGreaterThan(sequences.Count * 2, "several raw quotes collapse into one live quote");
    }

    private async Task<Guid> InstrumentAsync()
    {
        await using var scope = api.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MarketReadDb>();
        // Not the first or last id: the market hub tests produce quotes for those.
        return await db.Instruments.AsNoTracking().OrderBy(i => i.Id).Select(i => i.Id).Skip(1).FirstAsync(Ct);
    }

    private static MarketEvent Quote(Guid instrumentId, long sequence)
    {
        var now = TimeProvider.System.GetUtcNow();
        var eventId = Guid.CreateVersion7(now);
        return new MarketEvent
        {
            EventId = eventId,
            EventType = MarketEventType.Quote,
            InstrumentId = instrumentId,
            Source = "test",
            Feed = Feeds.Synthetic,
            ExchangeTime = now,
            ReceivedAt = now,
            ProviderSequence = sequence,
            Price = 100.25m,
            Bid = 100m,
            BidSize = 10,
            Ask = 100.5m,
            AskSize = 10,
            CorrelationId = eventId,
        };
    }
}
