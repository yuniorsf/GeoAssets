using Confluent.Kafka;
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
/// <see cref="KafkaIntegrationEventPublisher"/> and <see cref="KafkaIntegrationEventConsumer{TEvent}"/> against a live
/// Apache Kafka broker (XD01-527, <see cref="KafkaBroker"/>): a published envelope is consumed once with its headers, payload
/// and trace; the consumer's message-type filter skips — and commits past — other types; every consumer group sees every
/// message while the consumers of one group split the topic's partitions; and a poison message (no <c>messageId</c> header)
/// is skipped without blocking its partition: it is logged and committed past, never dead-lettered, which is what the last
/// test pins. A message whose handler throws is redelivered and dead-lettered instead (XD01-541, <see cref="KafkaRedeliveryLiveTests"/>).
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Messaging")]
public sealed class KafkaLiveMessagingTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const string Requested = IntegrationEventTypes.AssetMutationBatchRequestedV1;
    private const string Applied = IntegrationEventTypes.AssetMutationBatchAppliedV1;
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
    public async Task APublishedEnvelope_IsConsumedOnce_WithItsKeyHeadersPayloadAndTrace()
    {
        var topic = await TopicAsync("roundtrip");
        await using var consumer = await KafkaConsumerHost.StartAsync(topic, Group("roundtrip"));
        using var publisher = await PublisherAsync(topic);
        var traceId = ActivityTraceIdOf("4bf92f3577b34da6a3ce929d0e0e4736");
        var envelope = Envelope(Requested, out var batchId) with
        {
            CorrelationId = "corr-live-1",
            CausationId = "cause-live-1",
            TraceParent = $"00-{traceId}-00f067aa0ba902b7-01",
            Headers = new Dictionary<string, string>(StringComparer.Ordinal) { ["x-tenant-hint"] = "coelba" },
        };

        await publisher.PublishAsync(envelope);

        await Eventually.UntilAsync(() => consumer.Log.Handled.Count > 0, "the envelope is consumed");
        var delivery = consumer.Log.Handled.Should().ContainSingle().Subject;
        delivery.Message.BatchId.Should().Be(batchId);
        delivery.Context.MessageId.Should().Be(envelope.MessageId);
        delivery.Context.MessageType.Should().Be(Requested);
        delivery.Context.PartitionKey.Should().Be(envelope.PartitionKey);
        delivery.Context.ContentType.Should().Be(_serializer.ContentType);
        delivery.Context.CatalogInstanceId.Should().Be(Catalog);
        delivery.Context.CorrelationId.Should().Be("corr-live-1");
        delivery.Context.CausationId.Should().Be("cause-live-1");
        delivery.Context.TransportName.Should().Be("kafka");
        delivery.Context.DestinationName.Should().Be(topic);
        delivery.Context.TraceParent.Should().Contain(traceId, "the consumer continues the publisher's trace");
        delivery.Context.Headers.Should().Contain("x-tenant-hint", "coelba");
        consumer.Inbox.Processed.Should().ContainSingle().Which.Should().Be((envelope.MessageId, KafkaConsumerHost.ConsumerName));
    }

    [Fact]
    public async Task AConsumerFilteredToOneType_HandlesOnlyThatType_AndCommitsPastTheSkippedMessages()
    {
        var topic = await TopicAsync("type-filter");
        var group = Group("type-filter");
        await using var consumer = await KafkaConsumerHost.StartAsync(topic, group, options => options.MessageTypes.Add(Requested));
        using var publisher = await PublisherAsync(topic);
        var handled = Envelope(Requested, out _);

        await publisher.PublishAsync(Envelope(Applied, out _));
        await publisher.PublishAsync(handled);
        await publisher.PublishAsync(Envelope(Applied, out _));

        await Eventually.UntilAsync(async () => await CommittedOffsetAsync(group, topic, partition: 0) == 3, "the group's offset moves past all three messages");
        consumer.Log.Handled.Select(d => d.Context.MessageId).Should().Equal(handled.MessageId);
        consumer.Log.Attempts.Should().Be(1, "the skipped types never reach the handler");
        consumer.Inbox.Processed.Should().ContainSingle("a skipped message is not recorded in the inbox")
            .Which.Should().Be((handled.MessageId, KafkaConsumerHost.ConsumerName));
    }

    [Fact]
    public async Task TwoConsumerGroups_EachReceiveEveryMessage()
    {
        var topic = await TopicAsync("two-groups", partitions: 2);
        await using var first = await KafkaConsumerHost.StartAsync(topic, Group("first"));
        await using var second = await KafkaConsumerHost.StartAsync(topic, Group("second"));
        using var publisher = await PublisherAsync(topic);
        var published = Enumerable.Range(0, 6).Select(n => Envelope(Requested, out _)).ToList();

        await publisher.PublishBatchAsync(published);

        await Eventually.UntilAsync(() => first.Log.Handled.Count == 6 && second.Log.Handled.Count == 6, "both groups consume all six messages");
        var ids = published.Select(e => e.MessageId).ToList();
        first.Log.Handled.Select(d => d.Context.MessageId).Should().BeEquivalentTo(ids);
        second.Log.Handled.Select(d => d.Context.MessageId).Should().BeEquivalentTo(ids);
    }

    [Fact]
    public async Task TwoConsumersInOneGroup_SplitTheTopicsPartitions_EachMessageHandledOnce()
    {
        var topic = await TopicAsync("one-group", partitions: 2);
        var group = Group("one-group");
        await using var first = await KafkaConsumerHost.StartAsync(topic, group);
        await using var second = await KafkaConsumerHost.StartAsync(topic, group);
        await Eventually.UntilAsync(() => EachMemberOwnsOnePartitionAsync(group), "the group settles with one partition per consumer");
        using var publisher = await PublisherAsync(topic);
        var published = Enumerable.Range(0, 20).Select(i => Envelope(Requested, out _) with { PartitionKey = $"order-{i}" }).ToList();

        await publisher.PublishBatchAsync(published);

        (await MessagesPerPartitionAsync(topic, 2)).Should().OnlyContain(count => count > 0, "the keys spread the messages over both partitions");
        await Eventually.UntilAsync(() => first.Log.Handled.Count + second.Log.Handled.Count == 20, "the group consumes all twenty messages");
        var firstIds = first.Log.Handled.Select(d => d.Context.MessageId).ToList();
        var secondIds = second.Log.Handled.Select(d => d.Context.MessageId).ToList();
        firstIds.Should().NotBeEmpty().And.NotIntersectWith(secondIds, "a message goes to one consumer of the group");
        secondIds.Should().NotBeEmpty();
        firstIds.Concat(secondIds).Should().BeEquivalentTo(published.Select(e => e.MessageId));
    }

    [Fact]
    public async Task APoisonMessageWithoutAMessageId_IsSkipped_AndTheNextMessageOfItsPartitionIsHandled()
    {
        var topic = await TopicAsync("poison");
        var group = Group("poison");
        await using var consumer = await KafkaConsumerHost.StartAsync(topic, group);
        using var publisher = await PublisherAsync(topic);
        using (var raw = new ProducerBuilder<string?, byte[]>(new ProducerConfig { BootstrapServers = await KafkaBroker.BootstrapServersAsync() }).Build())
        {
            await raw.ProduceAsync(topic, new Message<string?, byte[]> { Key = "order-1", Value = [0x01, 0x02, 0x03] });
        }

        var valid = Envelope(Requested, out _);
        await publisher.PublishAsync(valid);

        await Eventually.UntilAsync(() => consumer.Log.Handled.Count > 0, "the message after the poison one is handled");
        await Eventually.UntilAsync(async () => await CommittedOffsetAsync(group, topic, partition: 0) == 2, "the group's offset moves past both messages");
        consumer.Log.Handled.Select(d => d.Context.MessageId).Should().Equal(valid.MessageId);
        consumer.Log.Attempts.Should().Be(1, "the poison message never reaches the handler");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private async Task<string> TopicAsync(string scenario, int partitions = 1)
    {
        var topic = await KafkaBroker.CreateTopicAsync(scenario, partitions);
        _topics.Add(topic);
        return topic;
    }

    private static string Group(string scenario) => $"it-{scenario}-{Guid.NewGuid():N}";

    private static async Task<KafkaIntegrationEventPublisher> PublisherAsync(string topic) => new(
        Options.Create(new KafkaPublisherOptions { BootstrapServers = await KafkaBroker.BootstrapServersAsync(), TopicName = topic }),
        new GeoAssetsActivitySource("1.0.0"),
        NullLogger<KafkaIntegrationEventPublisher>.Instance);

    private IntegrationEnvelope Envelope(string messageType, out Guid batchId)
    {
        batchId = Guid.NewGuid();
        return new IntegrationEnvelope(
            MessageId: Guid.NewGuid(),
            MessageType: messageType,
            SchemaVersion: IntegrationEventTypes.CurrentSchemaVersion,
            PartitionKey: "order-1",
            ContentType: _serializer.ContentType,
            Payload: _serializer.Serialize(AssetMutationBatchRequestedEvent.Create(
                Catalog, Guid.NewGuid(), "tests", "approver-1", [], TimeProvider.System, batchId: batchId)),
            OccurredAtUtc: TimeProvider.System.GetUtcNow(),
            CatalogInstanceId: Catalog,
            SourceService: "tests");
    }

    private static string ActivityTraceIdOf(string hex) => System.Diagnostics.ActivityTraceId.CreateFromString(hex).ToHexString();

    private static async Task<long> CommittedOffsetAsync(string group, string topic, int partition)
    {
        using var admin = await KafkaBroker.AdminAsync();
        var results = await admin.ListConsumerGroupOffsetsAsync(
            [new ConsumerGroupTopicPartitions(group, [new TopicPartition(topic, new Partition(partition))])]);
        return results.Single().Partitions.Single().Offset.Value;
    }

    private static async Task<bool> EachMemberOwnsOnePartitionAsync(string group)
    {
        using var admin = await KafkaBroker.AdminAsync();
        var described = (await admin.DescribeConsumerGroupsAsync([group])).ConsumerGroupDescriptions.Single();
        return described.State == ConsumerGroupState.Stable
            && described.Members.Count == 2
            && described.Members.All(member => member.Assignment.TopicPartitions.Count == 1);
    }

    private static async Task<IReadOnlyList<long>> MessagesPerPartitionAsync(string topic, int partitions)
    {
        using var probe = new ConsumerBuilder<Ignore, Ignore>(new ConsumerConfig
        {
            BootstrapServers = await KafkaBroker.BootstrapServersAsync(),
            GroupId = Group("watermarks"),
        }).Build();
        return [.. Enumerable.Range(0, partitions).Select(p =>
        {
            var watermarks = probe.QueryWatermarkOffsets(new TopicPartition(topic, new Partition(p)), TimeSpan.FromSeconds(10));
            return watermarks.High.Value - watermarks.Low.Value;
        })];
    }
}
