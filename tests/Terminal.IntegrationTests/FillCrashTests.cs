using System.Text.Json;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.IntegrationTests.Infrastructure;
using Terminal.Modules.PaperTrading;
using Terminal.Modules.PaperTrading.Data;
using Terminal.Modules.PaperTrading.Fills;
using Xunit;

namespace Terminal.IntegrationTests;

// Runs alone: its fill engine reads every quote on Kafka, so no other test may produce quotes meanwhile.
[CollectionDefinition(nameof(FillCrashTests), DisableParallelization = true)]
[Collection(nameof(FillCrashTests))]
public sealed class FillCrashTests(ApiFixture api)
{
    private static readonly TimeSpan CommitTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan OffsetsTimeout = TimeSpan.FromSeconds(5);
    private readonly PaperKit kit = new(api);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>plan-04 acceptance 8: killed after the fill committed but before the Kafka offset did.</summary>
    [Fact]
    public async Task A_restarted_fill_engine_reprocesses_the_quote_without_repeating_its_financial_effect()
    {
        using var user = await kit.CreateUserAsync(Ct);
        var tupras = await kit.InstrumentAsync("BIST:TUPRS", Ct);
        var order = await PaperKit.PlaceAcceptedAsync(user, PaperKit.Limit(tupras, "buy", 10, 100m), Ct);
        var now = TimeProvider.System.GetUtcNow();
        // A stopped clock keeps the quote inside the five-second window however long the group rebalance takes.
        var processor = new FillProcessor(
            kit.Services.GetRequiredService<IServiceScopeFactory>(),
            kit.Services.GetRequiredService<MarketSessions>(),
            new FixedTime(now));
        var groupId = $"paper-fill-engine-test-{Guid.NewGuid():N}";
        var kafka = new KafkaOptions { BootstrapServers = api.Messaging.KafkaBootstrapServers };
        var delivered = await ProduceAsync(PaperKit.Quote(tupras.Id, 99.90m, 100m, size: null, now));

        // First life: the quote's fills commit to PostgreSQL, then the process dies with the offset still on the quote.
        using (var crashed = new ConsumerBuilder<string, byte[]>(KafkaSetup.ConsumerConfig(kafka, groupId, AutoOffsetReset.Earliest)).Build())
        {
            crashed.Assign(delivered.TopicPartitionOffset);
            var result = crashed.Consume(CommitTimeout).ShouldNotBeNull();
            var quote = JsonSerializer.Deserialize(result.Message.Value, MarketJsonContext.Default.MarketEvent).ShouldNotBeNull();
            (await processor.ProcessAsync(quote, Ct)).ShouldBe(1);
            crashed.Commit([delivered.TopicPartitionOffset]);
            crashed.Close();
        }

        // Second life: the real engine in the same group is handed the quote again.
        var engine = new FillEngine(
            Options.Create(kafka),
            Options.Create(new FillEngineOptions { GroupId = groupId }),
            processor,
            TimeProvider.System,
            NullLogger<FillEngine>.Instance);
        await engine.StartAsync(Ct);
        try
        {
            (await WaitCommittedPastAsync(kafka, groupId, delivered.TopicPartitionOffset)).ShouldBeTrue("the restarted engine never moved past the quote");
        }
        finally
        {
            await engine.StopAsync(CancellationToken.None);
            engine.Dispose();
        }

        (await kit.ReadAsync(db => db.Fills.CountAsync(f => f.OrderId == order.Id, Ct))).ShouldBe(1);
        (await kit.LedgerAsync(order.Id)).Count(l => l.Kind == LedgerKinds.Trade).ShouldBe(1);
        var position = await kit.ReadAsync(db => db.Positions.AsNoTracking().SingleAsync(p => p.AccountId == user.AccountId, Ct));
        position.Quantity.ShouldBe(10m);
        (await kit.BalanceAsync(user.AccountId, "TRY")).Balance.ShouldBe(1_000_000m - 1000m - 0.40m);
        await kit.ShouldReconcileAsync(user.AccountId);
    }

    private async Task<DeliveryResult<string, byte[]>> ProduceAsync(MarketEvent quote)
    {
        using var producer = new ProducerBuilder<string, byte[]>(new ProducerConfig { BootstrapServers = api.Messaging.KafkaBootstrapServers }).Build();
        return await producer.ProduceAsync(
            MarketTopics.Quotes,
            new Message<string, byte[]>
            {
                Key = quote.InstrumentId.ToString(),
                Value = JsonSerializer.SerializeToUtf8Bytes(quote, MarketJsonContext.Default.MarketEvent),
            },
            Ct);
    }

    private static async Task<bool> WaitCommittedPastAsync(KafkaOptions kafka, string groupId, TopicPartitionOffset quote)
    {
        using var probe = new ConsumerBuilder<string, byte[]>(KafkaSetup.ConsumerConfig(kafka, groupId, AutoOffsetReset.Latest)).Build();
        var deadline = DateTimeOffset.UtcNow + CommitTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            var committed = probe.Committed([quote.TopicPartition], OffsetsTimeout).Single().Offset;
            if (committed.Value > quote.Offset.Value)
            {
                return true;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250), Ct);
        }

        return false;
    }
}
