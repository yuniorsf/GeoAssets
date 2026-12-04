using System.Globalization;
using System.Text;
using Confluent.Kafka;
using FluentAssertions;
using Xunit;

namespace GeoAssets.Workflow.Messaging.Kafka.Tests;

/// <summary>
/// The Kafka consumer's redelivery bookkeeping and dead letter (XD01-541), without a broker: a failed message holds its
/// partition with an exponential, capped backoff until its attempts are spent; a dead letter keeps the original message and
/// says where it came from and why it failed. The broker-side behaviour is <c>Live/KafkaRedeliveryLiveTests</c>.
/// </summary>
public sealed class KafkaRedeliveryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
    private static readonly TopicPartition P0 = new("orders", new Partition(0));
    private static readonly TopicPartition P1 = new("orders", new Partition(1));

    [Fact]
    public void Options_Defaults_RetryFiveTimesFromOneSecondUpToThirty_AndDeadLetterToTheTopicsDlq()
    {
        var options = new KafkaConsumerOptions { TopicName = "geoassets.workflow" };

        options.MaxDeliveryAttempts.Should().Be(5);
        options.RetryBackoff.Should().Be(TimeSpan.FromSeconds(1));
        options.MaxRetryBackoff.Should().Be(TimeSpan.FromSeconds(30));
        options.ResolveDeadLetterTopicName().Should().Be("geoassets.workflow.dlq");

        options.DeadLetterTopicName = "ops.dead-letters";
        options.ResolveDeadLetterTopicName().Should().Be("ops.dead-letters");
    }

    [Fact]
    public void BackoffFor_DoublesPerFailure_UpToTheMaximum()
    {
        var tracker = new KafkaRedeliveryTracker(10, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5));

        Enumerable.Range(1, 6).Select(tracker.BackoffFor).Should().Equal(
            TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        tracker.BackoffFor(int.MaxValue).Should().Be(TimeSpan.FromSeconds(5), "the doubling never overflows");
    }

    [Fact]
    public void RecordFailure_HoldsThePartitionUntilDue_ThenReleasesItAtTheFailedOffset()
    {
        var tracker = new KafkaRedeliveryTracker(3, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10));

        var first = tracker.RecordFailure(P0, new Offset(7), Now);

        first.Should().Be(new KafkaRedeliveryDecision(1, DeadLetter: false, TimeSpan.FromSeconds(1)));
        tracker.Gate(P0, new Offset(8)).Should().Be(KafkaDeliveryGate.Hold, "nothing behind the failed message is processed");
        tracker.Gate(P1, new Offset(8)).Should().Be(KafkaDeliveryGate.Process, "other partitions go on");
        tracker.TakeDue(Now + TimeSpan.FromMilliseconds(999)).Should().BeEmpty();
        tracker.TakeDue(Now + TimeSpan.FromSeconds(1)).Should().Equal(new TopicPartitionOffset(P0, new Offset(7)));
        tracker.TakeDue(Now + TimeSpan.FromSeconds(2)).Should().BeEmpty("a released partition is returned once");
        tracker.Gate(P0, new Offset(7)).Should().Be(KafkaDeliveryGate.Process, "the redelivery itself");
    }

    [Fact]
    public void RecordFailure_OfTheSameOffset_CountsAttempts_AndDeadLettersTheLast()
    {
        var tracker = new KafkaRedeliveryTracker(3, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10));

        tracker.RecordFailure(P0, new Offset(7), Now).Should().Be(new KafkaRedeliveryDecision(1, false, TimeSpan.FromSeconds(1)));
        tracker.RecordFailure(P0, new Offset(7), Now).Should().Be(new KafkaRedeliveryDecision(2, false, TimeSpan.FromSeconds(2)));
        tracker.RecordFailure(P0, new Offset(7), Now).Should().Be(new KafkaRedeliveryDecision(3, DeadLetter: true, TimeSpan.Zero));

        tracker.Complete(P0);
        tracker.PendingCount.Should().Be(0);
        tracker.RecordFailure(P0, new Offset(8), Now).Attempt.Should().Be(1, "another offset starts its own count");
    }

    [Fact]
    public void ASingleDeliveryAttempt_DeadLettersOnTheFirstFailure()
    {
        var tracker = new KafkaRedeliveryTracker(1, TimeSpan.Zero, TimeSpan.Zero);

        tracker.RecordFailure(P0, new Offset(0), Now).DeadLetter.Should().BeTrue();
    }

    [Fact]
    public void DeferDeadLetter_HoldsThePartitionForTheLongestBackoff_AndTheNextFailureDeadLettersAgain()
    {
        var tracker = new KafkaRedeliveryTracker(2, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10));
        tracker.RecordFailure(P0, new Offset(3), Now);
        tracker.RecordFailure(P0, new Offset(3), Now).DeadLetter.Should().BeTrue();

        tracker.DeferDeadLetter(P0, Now).Should().Be(TimeSpan.FromSeconds(10));

        tracker.Gate(P0, new Offset(4)).Should().Be(KafkaDeliveryGate.Hold);
        tracker.TakeDue(Now + TimeSpan.FromSeconds(9)).Should().BeEmpty();
        tracker.TakeDue(Now + TimeSpan.FromSeconds(10)).Should().Equal(new TopicPartitionOffset(P0, new Offset(3)));
        tracker.RecordFailure(P0, new Offset(3), Now).Should().Be(new KafkaRedeliveryDecision(3, DeadLetter: true, TimeSpan.Zero));
    }

    [Fact]
    public void Gate_ALaterOffsetAfterTheRelease_MeansTheFailedMessageIsGone_AndForgetsIt()
    {
        var tracker = new KafkaRedeliveryTracker(3, TimeSpan.Zero, TimeSpan.Zero);
        tracker.RecordFailure(P0, new Offset(7), Now);
        tracker.TakeDue(Now);

        tracker.Gate(P0, new Offset(9)).Should().Be(KafkaDeliveryGate.FailedMessageGone);
        tracker.PendingCount.Should().Be(0);
        tracker.Gate(P0, new Offset(10)).Should().Be(KafkaDeliveryGate.Process);
    }

    [Fact]
    public void Forget_DropsTheRevokedPartitionsOnly()
    {
        var tracker = new KafkaRedeliveryTracker(3, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10));
        tracker.RecordFailure(P0, new Offset(1), Now);
        tracker.RecordFailure(P1, new Offset(2), Now);

        tracker.Forget([P0]);

        tracker.Gate(P0, new Offset(5)).Should().Be(KafkaDeliveryGate.Process);
        tracker.Gate(P1, new Offset(5)).Should().Be(KafkaDeliveryGate.Hold);
    }

    [Fact]
    public void Constructor_RejectsInvalidSettings()
    {
        FluentActions.Invoking(() => new KafkaRedeliveryTracker(0, TimeSpan.Zero, TimeSpan.Zero)).Should().Throw<ArgumentOutOfRangeException>();
        FluentActions.Invoking(() => new KafkaRedeliveryTracker(1, TimeSpan.FromSeconds(-1), TimeSpan.Zero)).Should().Throw<ArgumentOutOfRangeException>();
        FluentActions.Invoking(() => new KafkaRedeliveryTracker(1, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1))).Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void DeadLetter_KeepsTheOriginalMessage_AndAddsWhereItCameFromAndWhyItFailed()
    {
        var originalHeaders = new Headers
        {
            { "messageId", Encoding.UTF8.GetBytes("6f1e4c2a-0000-4000-8000-000000000001") },
            { "traceparent", Encoding.UTF8.GetBytes("00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01") },
            { KafkaDeadLetterHeaders.Attempts, Encoding.UTF8.GetBytes("99") },
        };
        var failed = new ConsumeResult<string?, byte[]>
        {
            TopicPartitionOffset = new TopicPartitionOffset("orders", new Partition(2), new Offset(41)),
            Message = new Message<string?, byte[]>
            {
                Key = "order-1",
                Value = [1, 2, 3],
                Timestamp = new Timestamp(1_700_000_000_000, TimestampType.LogAppendTime),
                Headers = originalHeaders,
            },
        };
        var options = new KafkaConsumerOptions { GroupId = "kernel.apply", ConsumerName = "asset-mutation-apply" };
        var failure = new InvalidOperationException(new string('x', 2000));

        var deadLetter = KafkaDeadLetterHeaders.BuildMessage(failed, options, attempts: 5, failure, Now);

        deadLetter.Key.Should().Be("order-1");
        deadLetter.Value.Should().Equal(1, 2, 3);
        deadLetter.Timestamp.Should().Be(new Timestamp(1_700_000_000_000, TimestampType.CreateTime), "a producer sets only a create time");
        Header(deadLetter, "messageId").Should().Be("6f1e4c2a-0000-4000-8000-000000000001");
        Header(deadLetter, "traceparent").Should().StartWith("00-4bf92f3577b34da6a3ce929d0e0e4736");
        Header(deadLetter, KafkaDeadLetterHeaders.OriginalTopic).Should().Be("orders");
        Header(deadLetter, KafkaDeadLetterHeaders.OriginalPartition).Should().Be("2");
        Header(deadLetter, KafkaDeadLetterHeaders.OriginalOffset).Should().Be("41");
        Header(deadLetter, KafkaDeadLetterHeaders.ConsumerGroup).Should().Be("kernel.apply");
        Header(deadLetter, KafkaDeadLetterHeaders.ConsumerName).Should().Be("asset-mutation-apply");
        Header(deadLetter, KafkaDeadLetterHeaders.Attempts).Should().Be("5", "an earlier dead letter's header is replaced");
        Header(deadLetter, KafkaDeadLetterHeaders.ExceptionType).Should().Be(typeof(InvalidOperationException).FullName);
        Header(deadLetter, KafkaDeadLetterHeaders.ExceptionMessage).Should().HaveLength(KafkaDeadLetterHeaders.MaxExceptionMessageLength);
        DateTimeOffset.Parse(Header(deadLetter, KafkaDeadLetterHeaders.FailedAt), CultureInfo.InvariantCulture).Should().Be(Now);
        deadLetter.Headers.Count(h => string.Equals(h.Key, KafkaDeadLetterHeaders.Attempts, StringComparison.Ordinal)).Should().Be(1);
    }

    private static string Header(Message<string?, byte[]> message, string key) =>
        Encoding.UTF8.GetString(message.Headers.Single(h => string.Equals(h.Key, key, StringComparison.Ordinal)).GetValueBytes());
}
