using Confluent.Kafka;
using Confluent.Kafka.Admin;
using FluentAssertions;
using GeoAssets.Core.Messaging;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Infrastructure.Observability;
using GeoAssets.Workflow.Messaging.Protobuf;
using GeoAssets.Workflow.Messaging.Testing;
using GeoAssets.Workflow.Notifications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using Xunit.Abstractions;

namespace GeoAssets.Workflow.Messaging.Kafka.Tests.Live;

/// <summary>
/// The kernel's and every silo's target-ledger consumer on the shared workflow topic, against a live Apache Kafka broker
/// (XD01-611): registered as <c>AddServerTargetLedger</c> registers it — <c>AddKafkaIntegrationConsumer&lt;OrderStateChangedEvent, …&gt;</c>
/// over the <c>WorkflowKafkaConsumer</c> section, naming no message types — it handles the topic's order state changes and
/// skips every other message on it (the saga's batches and replies, the ledger's own events): none is decoded as an order
/// state change, none dead-lettered, and the group's offset moves past them all.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Messaging")]
public sealed class KafkaLedgerConsumerTypeFilterLiveTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const string ConsumerName = "tests.kafka-ledger";
    private const string Catalog = "kernel";

    private readonly ProtobufIntegrationMessageSerializer _serializer = new();
    private readonly List<string> _topics = [];

    public async Task InitializeAsync()
    {
        await KafkaBroker.BootstrapServersAsync();
        output.WriteLine($"Kafka container ({KafkaBroker.Image}) startup: {KafkaBroker.StartupTime.TotalSeconds:0.00} s");
    }

    public Task DisposeAsync() => KafkaBroker.DeleteTopicsAsync([.. _topics]);

    [Fact]
    public async Task TheLedgerConsumer_HandlesOnlyTheOrderStateChanges_AndSkipsAndCommitsPastEveryOtherTypeWithoutDeadLettering()
    {
        var topic = await TopicAsync(await KafkaBroker.CreateTopicAsync("ledger-shared"));
        var deadLetters = await TopicAsync(topic + KafkaConsumerOptions.DeadLetterTopicSuffix, create: true);
        var group = $"it-ledger-{Guid.NewGuid():N}";
        var log = new DeliveryLog<OrderStateChangedEvent>();
        var inbox = new ConcurrentInbox();
        using var host = await StartLedgerConsumerAsync(topic, group, log, inbox);
        using var publisher = await PublisherAsync(topic);
        var requested = AssetMutationBatchRequestedEvent.Create(
            Catalog, Guid.NewGuid(), "neutral-operator", "approver-1", [], TimeProvider.System, batchId: Guid.NewGuid());
        var closed = new OrderStateChangedEvent(
            "order-611", "pole-attachment", "InProgress", "Closed", "user-1", TimeProvider.System.GetUtcNow(),
            VerticalId: "neutral-operator", IsTerminal: true, OrganizationId: Guid.NewGuid());
        var stateChange = Envelope(IntegrationEventTypes.OrderStateChangedV1, _serializer.Serialize(closed));

        await publisher.PublishAsync(Envelope(IntegrationEventTypes.AssetMutationBatchRequestedV1, _serializer.Serialize(requested)));
        await publisher.PublishAsync(Envelope(IntegrationEventTypes.AssetMutationBatchAppliedV1, _serializer.Serialize(AssetBatchAppliedEvent.Create(
            requested.BatchId, Catalog, requested.OrganizationId, "kernel", "approver-1", [], TimeProvider.System, sourceVerticalId: "neutral-operator"))));
        await publisher.PublishAsync(Envelope(IntegrationEventTypes.AssetMutationBatchRejectedV1, _serializer.Serialize(
            AssetMutationBatchRejectedEvent.For(requested, AssetMutationBatchRejectionCodes.FeatureNotFound, "not found", ["f-1"], TimeProvider.System))));
        await publisher.PublishAsync(stateChange);
        await host.StartAsync();
        try
        {
            await Eventually.UntilAsync(async () => await CommittedOffsetAsync(group, topic) == 4, "the group's offset moves past all four messages");
        }
        finally
        {
            await host.StopAsync();
        }

        log.Handled.Should().ContainSingle("only the order state change is handled").Which.Message.Should().BeEquivalentTo(closed);
        log.Attempts.Should().Be(1, "no other type is ever decoded and handed to the ledger");
        inbox.Processed.Should().ContainSingle().Which.Should().Be((stateChange.MessageId, ConsumerName));
        (await MessageCountAsync(deadLetters)).Should().Be(0, "a message of another type is skipped, not dead-lettered");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static async Task<IHost> StartLedgerConsumerAsync(
        string topic, string group, DeliveryLog<OrderStateChangedEvent> log, ConcurrentInbox inbox)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [$"{KafkaConsumerOptions.SectionName}:BootstrapServers"] = await KafkaBroker.BootstrapServersAsync(),
            [$"{KafkaConsumerOptions.SectionName}:TopicName"] = topic,
            [$"{KafkaConsumerOptions.SectionName}:GroupId"] = group,
            [$"{KafkaConsumerOptions.SectionName}:ConsumerName"] = ConsumerName,
            [$"{KafkaConsumerOptions.SectionName}:MaxDeliveryAttempts"] = "2",
            [$"{KafkaConsumerOptions.SectionName}:RetryBackoff"] = "00:00:00.100",
            [$"{KafkaConsumerOptions.SectionName}:MaxRetryBackoff"] = "00:00:00.200",
        }).Build();
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddLogging();
        builder.Services.AddSingleton(new GeoAssetsActivitySource("1.0.0"));
        builder.Services.AddSingleton<IIntegrationMessageSerializer, ProtobufIntegrationMessageSerializer>();
        builder.Services.AddSingleton<IIdempotentInbox>(inbox);
        builder.Services.AddSingleton(log);
        builder.Services.AddKafkaIntegrationConsumer<OrderStateChangedEvent, LoggingHandler<OrderStateChangedEvent>>(configuration);
        return builder.Build();
    }

    private async Task<string> TopicAsync(string name, bool create = false)
    {
        if (create)
        {
            using var admin = await KafkaBroker.AdminAsync();
            await admin.CreateTopicsAsync([new TopicSpecification { Name = name, NumPartitions = 1, ReplicationFactor = 1 }]);
        }

        _topics.Add(name);
        return name;
    }

    private static async Task<KafkaIntegrationEventPublisher> PublisherAsync(string topic) => new(
        Options.Create(new KafkaPublisherOptions { BootstrapServers = await KafkaBroker.BootstrapServersAsync(), TopicName = topic }),
        new GeoAssetsActivitySource("1.0.0"),
        NullLogger<KafkaIntegrationEventPublisher>.Instance);

    private IntegrationEnvelope Envelope(string messageType, byte[] payload) => new(
        MessageId: Guid.NewGuid(),
        MessageType: messageType,
        SchemaVersion: IntegrationEventTypes.CurrentSchemaVersion,
        PartitionKey: "order-611",
        ContentType: _serializer.ContentType,
        Payload: payload,
        OccurredAtUtc: TimeProvider.System.GetUtcNow(),
        CatalogInstanceId: Catalog,
        SourceService: "tests");

    private static async Task<long> CommittedOffsetAsync(string group, string topic)
    {
        using var admin = await KafkaBroker.AdminAsync();
        var results = await admin.ListConsumerGroupOffsetsAsync(
            [new ConsumerGroupTopicPartitions(group, [new TopicPartition(topic, new Partition(0))])]);
        return results.Single().Partitions.Single().Offset.Value;
    }

    private static async Task<long> MessageCountAsync(string topic)
    {
        using var probe = new ConsumerBuilder<Ignore, Ignore>(new ConsumerConfig
        {
            BootstrapServers = await KafkaBroker.BootstrapServersAsync(),
            GroupId = $"it-watermarks-{Guid.NewGuid():N}",
        }).Build();
        var watermarks = probe.QueryWatermarkOffsets(new TopicPartition(topic, new Partition(0)), TimeSpan.FromSeconds(10));
        return watermarks.High.Value - watermarks.Low.Value;
    }
}
