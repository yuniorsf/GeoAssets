using System.Text;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using FluentAssertions;
using GeoAssets.Core.Messaging;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Infrastructure.Observability;
using GeoAssets.Workflow.Messaging.Protobuf;
using GeoAssets.Workflow.Messaging.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using Xunit.Abstractions;

namespace GeoAssets.Workflow.Messaging.Kafka.Tests.Live;

/// <summary>
/// <see cref="KafkaIntegrationEventConsumer{TEvent}"/>'s redelivery and dead letter against a live Apache Kafka broker
/// (XD01-541): a message whose handler throws is read again from its offset and handled; one whose handler always throws
/// is published, after its attempts, to the dead-letter topic with its origin and failure in <c>dlq-*</c> headers, and only
/// then committed; a later message of the partition is neither handled nor committed while an earlier one is failing; and
/// a failing message holds only its own partition.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Messaging")]
public sealed class KafkaRedeliveryLiveTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const string Requested = IntegrationEventTypes.AssetMutationBatchRequestedV1;
    private const string Catalog = "kafka-live-catalog";

    private readonly ProtobufIntegrationMessageSerializer _serializer = new();
    private readonly List<string> _topics = [];

    public async Task InitializeAsync()
    {
        await KafkaBroker.BootstrapServersAsync();
        output.WriteLine($"Kafka container ({KafkaBroker.Image}) startup: {KafkaBroker.StartupTime.TotalSeconds:0.00} s");
    }

    public Task DisposeAsync() => KafkaBroker.DeleteTopicsAsync([.. _topics]);

    [Fact]
    public async Task AMessageWhoseHandlerThrowsOnce_IsRedeliveredFromItsOffset_AndThenHandledAndCommitted()
    {
        var topic = await TopicAsync("redeliver-once");
        var deadLetters = await NamedTopicAsync(topic + KafkaConsumerOptions.DeadLetterTopicSuffix);
        var group = Group("redeliver-once");
        await using var consumer = await KafkaConsumerHost.StartAsync(topic, group, FastRetries(maxAttempts: 5));
        consumer.Log.BeforeHandle = (_, _, attempt) =>
            attempt == 1 ? throw new InvalidOperationException("transient: the catalog is busy") : Task.CompletedTask;
        using var publisher = await PublisherAsync(topic);
        var envelope = Envelope(out _);

        await publisher.PublishAsync(envelope);

        await Eventually.UntilAsync(() => consumer.Log.Handled.Count > 0, "the message is handled on its redelivery");
        await Eventually.UntilAsync(async () => await CommittedOffsetAsync(group, topic, 0) == 1, "the group's offset moves past it");
        consumer.Log.Attempts.Should().Be(2, "one failed delivery, then the successful one");
        consumer.Log.Handled.Should().ContainSingle().Which.Context.MessageId.Should().Be(envelope.MessageId);
        consumer.Inbox.Processed.Should().ContainSingle().Which.Should().Be((envelope.MessageId, KafkaConsumerHost.ConsumerName));
        (await MessageCountAsync(deadLetters, 0)).Should().Be(0, "a message that was handled is not dead-lettered");
    }

    [Fact]
    public async Task AMessageWhoseHandlerAlwaysThrows_IsDeadLetteredAfterItsAttempts_WithItsOrigin_AndThePartitionMovesOn()
    {
        var topic = await TopicAsync("dead-letter");
        var deadLetters = await NamedTopicAsync(topic + KafkaConsumerOptions.DeadLetterTopicSuffix);
        var group = Group("dead-letter");
        await using var consumer = await KafkaConsumerHost.StartAsync(topic, group, FastRetries(maxAttempts: 3));
        using var publisher = await PublisherAsync(topic);
        var failing = Envelope(out _) with { CorrelationId = "corr-dlq-1" };
        var next = Envelope(out _);
        consumer.Log.BeforeHandle = (_, context, _) => context.MessageId == failing.MessageId
            ? throw new InvalidOperationException("permanent: the batch names an unknown feature")
            : Task.CompletedTask;

        await publisher.PublishAsync(failing);
        await publisher.PublishAsync(next);

        await Eventually.UntilAsync(() => consumer.Log.Handled.Count > 0, "the message after the dead-lettered one is handled");
        await Eventually.UntilAsync(async () => await CommittedOffsetAsync(group, topic, 0) == 2, "the group's offset moves past both messages");
        consumer.Log.Attempts.Should().Be(4, "three failed deliveries of the first message, then the second one");
        consumer.Log.Handled.Select(d => d.Context.MessageId).Should().Equal(next.MessageId);
        consumer.Inbox.Processed.Should().ContainSingle("a dead-lettered message is not recorded in the inbox")
            .Which.Should().Be((next.MessageId, KafkaConsumerHost.ConsumerName));

        var deadLetter = (await ReadAsync(deadLetters, expected: 1)).Should().ContainSingle().Subject.Message;
        deadLetter.Key.Should().Be(failing.PartitionKey);
        deadLetter.Value.Should().Equal(failing.Payload.ToArray(), "the dead letter carries the original payload");
        Header(deadLetter, "messageId").Should().Be(failing.MessageId.ToString("D"));
        Header(deadLetter, "messageType").Should().Be(Requested);
        Header(deadLetter, "correlationId").Should().Be("corr-dlq-1");
        Header(deadLetter, KafkaDeadLetterHeaders.OriginalTopic).Should().Be(topic);
        Header(deadLetter, KafkaDeadLetterHeaders.OriginalPartition).Should().Be("0");
        Header(deadLetter, KafkaDeadLetterHeaders.OriginalOffset).Should().Be("0");
        Header(deadLetter, KafkaDeadLetterHeaders.ConsumerGroup).Should().Be(group);
        Header(deadLetter, KafkaDeadLetterHeaders.ConsumerName).Should().Be(KafkaConsumerHost.ConsumerName);
        Header(deadLetter, KafkaDeadLetterHeaders.Attempts).Should().Be("3");
        Header(deadLetter, KafkaDeadLetterHeaders.ExceptionType).Should().Be(typeof(InvalidOperationException).FullName);
        Header(deadLetter, KafkaDeadLetterHeaders.ExceptionMessage).Should().Be("permanent: the batch names an unknown feature");
    }

    [Fact]
    public async Task ALaterMessage_IsNeitherHandledNorCommitted_WhileAnEarlierOneOfItsPartitionFails()
    {
        var topic = await TopicAsync("no-commit-past");
        await NamedTopicAsync(topic + KafkaConsumerOptions.DeadLetterTopicSuffix);
        var group = Group("no-commit-past");
        await using var consumer = await KafkaConsumerHost.StartAsync(topic, group, FastRetries(maxAttempts: 1000));
        using var publisher = await PublisherAsync(topic);
        var failing = Envelope(out _);
        var later = Envelope(out _);
        var recovered = false;
        consumer.Log.BeforeHandle = (_, context, _) => context.MessageId == failing.MessageId && !Volatile.Read(ref recovered)
            ? throw new TimeoutException("transient: the kernel is unreachable")
            : Task.CompletedTask;

        await publisher.PublishAsync(failing);
        await publisher.PublishAsync(later);

        await Eventually.UntilAsync(() => consumer.Log.Attempts >= 4, "the failing message is delivered again and again");
        consumer.Log.Handled.Should().BeEmpty("the later message waits behind the failing one");
        (await CommittedOffsetAsync(group, topic, 0)).Should().Be(Offset.Unset.Value, "nothing is committed past the failing message");

        Volatile.Write(ref recovered, true);

        await Eventually.UntilAsync(async () => await CommittedOffsetAsync(group, topic, 0) == 2, "both messages are committed once it recovers");
        consumer.Log.Handled.Select(d => d.Context.MessageId).Should().Equal([failing.MessageId, later.MessageId], "in partition order");
    }

    [Fact]
    public async Task AFailingMessage_HoldsOnlyItsOwnPartition()
    {
        var topic = await TopicAsync("partition-pause", partitions: 2);
        await NamedTopicAsync(topic + KafkaConsumerOptions.DeadLetterTopicSuffix);
        var group = Group("partition-pause");
        await using var consumer = await KafkaConsumerHost.StartAsync(topic, group, FastRetries(maxAttempts: 1000));
        var failing = Envelope(out _);
        var other = Envelope(out _);
        var recovered = false;
        consumer.Log.BeforeHandle = (_, context, _) => context.MessageId == failing.MessageId && !Volatile.Read(ref recovered)
            ? throw new TimeoutException("transient: the kernel is unreachable")
            : Task.CompletedTask;

        await ProduceToPartitionAsync(topic, 0, failing);
        await ProduceToPartitionAsync(topic, 1, other);

        await Eventually.UntilAsync(() => consumer.Log.Handled.Count > 0, "the other partition's message is handled");
        await Eventually.UntilAsync(async () => await CommittedOffsetAsync(group, topic, 1) == 1, "the other partition is committed");
        consumer.Log.Handled.Select(d => d.Context.MessageId).Should().Equal(other.MessageId);
        (await CommittedOffsetAsync(group, topic, 0)).Should().Be(Offset.Unset.Value, "the failing partition is not committed");

        Volatile.Write(ref recovered, true);

        await Eventually.UntilAsync(async () => await CommittedOffsetAsync(group, topic, 0) == 1, "the failing partition is committed once it recovers");
        consumer.Log.Handled.Select(d => d.Context.MessageId).Should().BeEquivalentTo([other.MessageId, failing.MessageId]);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static Action<KafkaConsumerOptions> FastRetries(int maxAttempts) => options =>
    {
        options.MaxDeliveryAttempts = maxAttempts;
        options.RetryBackoff = TimeSpan.FromMilliseconds(100);
        options.MaxRetryBackoff = TimeSpan.FromMilliseconds(200);
    };

    private async Task<string> TopicAsync(string scenario, int partitions = 1)
    {
        var topic = await KafkaBroker.CreateTopicAsync(scenario, partitions);
        _topics.Add(topic);
        return topic;
    }

    private async Task<string> NamedTopicAsync(string name)
    {
        using var admin = await KafkaBroker.AdminAsync();
        await admin.CreateTopicsAsync([new TopicSpecification { Name = name, NumPartitions = 1, ReplicationFactor = 1 }]);
        _topics.Add(name);
        return name;
    }

    private static string Group(string scenario) => $"it-{scenario}-{Guid.NewGuid():N}";

    private static async Task<KafkaIntegrationEventPublisher> PublisherAsync(string topic) => new(
        Options.Create(new KafkaPublisherOptions { BootstrapServers = await KafkaBroker.BootstrapServersAsync(), TopicName = topic }),
        new GeoAssetsActivitySource("1.0.0"),
        NullLogger<KafkaIntegrationEventPublisher>.Instance);

    private static async Task ProduceToPartitionAsync(string topic, int partition, IntegrationEnvelope envelope)
    {
        using var producer = new ProducerBuilder<string?, byte[]>(new ProducerConfig { BootstrapServers = await KafkaBroker.BootstrapServersAsync() }).Build();
        await producer.ProduceAsync(new TopicPartition(topic, new Partition(partition)), new Message<string?, byte[]>
        {
            Key = envelope.PartitionKey,
            Value = envelope.Payload.ToArray(),
            Headers = KafkaIntegrationEventPublisher.BuildEnvelopeHeaders(envelope, activity: null),
        });
    }

    private IntegrationEnvelope Envelope(out Guid batchId)
    {
        batchId = Guid.NewGuid();
        return new IntegrationEnvelope(
            MessageId: Guid.NewGuid(),
            MessageType: Requested,
            SchemaVersion: IntegrationEventTypes.CurrentSchemaVersion,
            PartitionKey: "order-1",
            ContentType: _serializer.ContentType,
            Payload: _serializer.Serialize(AssetMutationBatchRequestedEvent.Create(
                Catalog, Guid.NewGuid(), "tests", "approver-1", [], TimeProvider.System, batchId: batchId)),
            OccurredAtUtc: TimeProvider.System.GetUtcNow(),
            CatalogInstanceId: Catalog,
            SourceService: "tests");
    }

    private static async Task<long> CommittedOffsetAsync(string group, string topic, int partition)
    {
        using var admin = await KafkaBroker.AdminAsync();
        var results = await admin.ListConsumerGroupOffsetsAsync(
            [new ConsumerGroupTopicPartitions(group, [new TopicPartition(topic, new Partition(partition))])]);
        return results.Single().Partitions.Single().Offset.Value;
    }

    private static async Task<long> MessageCountAsync(string topic, int partition)
    {
        using var probe = new ConsumerBuilder<Ignore, Ignore>(new ConsumerConfig
        {
            BootstrapServers = await KafkaBroker.BootstrapServersAsync(),
            GroupId = Group("watermarks"),
        }).Build();
        var watermarks = probe.QueryWatermarkOffsets(new TopicPartition(topic, new Partition(partition)), TimeSpan.FromSeconds(10));
        return watermarks.High.Value - watermarks.Low.Value;
    }

    private static async Task<IReadOnlyList<ConsumeResult<string?, byte[]>>> ReadAsync(string topic, int expected)
    {
        using var reader = new ConsumerBuilder<string?, byte[]>(new ConsumerConfig
        {
            BootstrapServers = await KafkaBroker.BootstrapServersAsync(),
            GroupId = Group("dlq-reader"),
            EnableAutoCommit = false,
        }).Build();
        reader.Assign(new TopicPartitionOffset(topic, new Partition(0), Offset.Beginning));
        var read = new List<ConsumeResult<string?, byte[]>>();
        await Eventually.UntilAsync(() =>
        {
            if (reader.Consume(TimeSpan.FromMilliseconds(200)) is { Message: not null } result) read.Add(result);
            return read.Count >= expected;
        }, $"{expected} message(s) on {topic}");
        return read;
    }

    private static string Header(Message<string?, byte[]> message, string key) =>
        Encoding.UTF8.GetString(message.Headers.Single(h => string.Equals(h.Key, key, StringComparison.Ordinal)).GetValueBytes());
}
