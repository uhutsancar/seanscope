using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Options;
using Terminal.Contracts.Market;
using Terminal.Hosting;

namespace Terminal.Modules.MarketRead.Providers;

/// <summary>The API never calls a provider: it sends the worker a command on ops.commands.v1 (plan-05 §2, §3).</summary>
internal sealed class OpsCommandPublisher(IOptions<KafkaOptions> options) : IDisposable
{
    private static readonly TimeSpan FlushTimeout = TimeSpan.FromSeconds(5);

    private readonly IProducer<string, byte[]> producer =
        new ProducerBuilder<string, byte[]>(KafkaSetup.ProducerConfig(options.Value)).Build();

    public Task PublishAsync(OpsCommand command, CancellationToken cancellationToken) =>
        producer.ProduceAsync(
            OpsTopics.Commands,
            new Message<string, byte[]>
            {
                Key = command.CommandId.ToString(),
                Value = JsonSerializer.SerializeToUtf8Bytes(command, OpsJsonContext.Default.OpsCommand),
            },
            cancellationToken);

    public void Dispose()
    {
        producer.Flush(FlushTimeout);
        producer.Dispose();
    }
}
