using System.Reflection;
using Confluent.Kafka;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Terminal.Hosting;
using Xunit;

namespace Terminal.UnitTests;

public sealed class CommitThroughRebalanceTests
{
    [Theory]
    [InlineData(ErrorCode.IllegalGeneration)]
    [InlineData(ErrorCode.RebalanceInProgress)]
    [InlineData(ErrorCode.UnknownMemberId)]
    public void A_commit_rejected_by_a_rebalance_keeps_the_consumer_running(ErrorCode code)
    {
        var consumer = CommitFailingConsumer.Create(code);

        Should.NotThrow(() => consumer.CommitThroughRebalance(NullLogger.Instance));
    }

    [Fact]
    public void Any_other_commit_failure_still_reaches_the_restart_loop()
    {
        var consumer = CommitFailingConsumer.Create(ErrorCode.Local_Transport);

        Should.Throw<KafkaException>(() => consumer.CommitThroughRebalance(NullLogger.Instance))
            .Error.Code.ShouldBe(ErrorCode.Local_Transport);
    }

    public class CommitFailingConsumer : DispatchProxy
    {
        private ErrorCode code;

        public static IConsumer<string, byte[]> Create(ErrorCode code)
        {
            var consumer = Create<IConsumer<string, byte[]>, CommitFailingConsumer>();
            ((CommitFailingConsumer)(object)consumer).code = code;
            return consumer;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            "Commit" => throw new KafkaException(code),
            "get_MemberId" => "member-1",
            _ => throw new NotSupportedException(targetMethod?.Name),
        };
    }
}
