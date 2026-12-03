using Azure.Messaging.ServiceBus;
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

namespace GeoAssets.Workflow.Messaging.ServiceBus.Tests.Live;

/// <summary>
/// <see cref="ServiceBusIntegrationEventPublisher"/> and <see cref="ServiceBusIntegrationEventConsumer{TEvent}"/> against the
/// Azure Service Bus Emulator (XD01-527, <see cref="ServiceBusEmulator"/>; entities in <c>Live/Config.json</c>): a published
/// envelope is consumed once with its properties, payload and trace; the subscriptions' filter rules (a correlation filter on
/// the subject, a SQL filter) route each message type; the consumer's own message-type filter completes other types without
/// handling them; a poison message is dead-lettered; a handler failure is abandoned and redelivered; and one that keeps failing
/// is dead-lettered by the broker after the subscription's MaxDeliveryCount.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Messaging")]
public sealed class ServiceBusLiveMessagingTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const string Requested = IntegrationEventTypes.AssetMutationBatchRequestedV1;
    private const string Applied = IntegrationEventTypes.AssetMutationBatchAppliedV1;
    private const string Rejected = IntegrationEventTypes.AssetMutationBatchRejectedV1;
    private const string Catalog = "servicebus-live-catalog";

    private readonly ProtobufIntegrationMessageSerializer _serializer = new();

    public async Task InitializeAsync()
    {
        await ServiceBusEmulator.ConnectionStringAsync();
        output.WriteLine($"Service Bus Emulator ({ServiceBusEmulator.Image}) startup: {ServiceBusEmulator.StartupTime.TotalSeconds:0.00} s");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task APublishedEnvelope_IsConsumedOnce_WithItsPropertiesPayloadAndTrace()
    {
        await using var consumer = await ServiceBusConsumerHost.StartAsync("it.roundtrip", "all");
        await using var publisher = await PublisherAsync("it.roundtrip");
        var traceId = "4bf92f3577b34da6a3ce929d0e0e4736";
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
        delivery.Context.TransportName.Should().Be("servicebus");
        delivery.Context.DestinationName.Should().Be("it.roundtrip");
        delivery.Context.TraceParent.Should().Contain(traceId, "the consumer continues the publisher's trace");
        delivery.Context.Headers.Should().Contain("x-tenant-hint", "coelba");
        consumer.Inbox.Processed.Should().ContainSingle().Which.Should().Be((envelope.MessageId, ServiceBusConsumerHost.ConsumerName));
        await AssertEmptyAsync("it.roundtrip", "all");
    }

    [Fact]
    public async Task TheSubscriptionsFilterRules_RouteEachMessageTypeToItsSubscriptionOnly()
    {
        // Neither consumer filters by type itself: what each one gets is what its subscription's rule let through.
        await using var requestedOnly = await ServiceBusConsumerHost.StartAsync("it.filters", "requested-only");
        await using var appliedOnly = await ServiceBusConsumerHost.StartAsync("it.filters", "applied-only");
        await using var publisher = await PublisherAsync("it.filters");
        var requested = Envelope(Requested, out _);
        var rejected = Envelope(Rejected, out _);
        var applied = Envelope(Applied, out _);
        var lastRequested = Envelope(Requested, out _);
        var lastApplied = Envelope(Applied, out _);

        // Delivered in order, one at a time: by the time the last messages arrive, anything a rule let through came first.
        foreach (var envelope in new[] { requested, rejected, applied, lastRequested, lastApplied })
            await publisher.PublishAsync(envelope);

        await Eventually.UntilAsync(
            () => requestedOnly.Log.Handled.Any(d => d.Context.MessageId == lastRequested.MessageId)
                && appliedOnly.Log.Handled.Any(d => d.Context.MessageId == lastApplied.MessageId),
            "the last message of each type reaches its subscription");
        requestedOnly.Log.Handled.Select(d => d.Context.MessageId).Should().Equal(requested.MessageId, lastRequested.MessageId);
        appliedOnly.Log.Handled.Select(d => d.Context.MessageId).Should().Equal(applied.MessageId, lastApplied.MessageId);
    }

    [Fact]
    public async Task AConsumerFilteredToOneType_CompletesTheOtherTypesWithoutHandlingThem()
    {
        await using var consumer = await ServiceBusConsumerHost.StartAsync("it.type-filter", "all", options => options.MessageTypes.Add(Requested));
        await using var publisher = await PublisherAsync("it.type-filter");
        var handled = Envelope(Requested, out _);

        await publisher.PublishAsync(Envelope(Applied, out _));
        await publisher.PublishAsync(handled);
        await publisher.PublishAsync(Envelope(Rejected, out _));

        await Eventually.UntilAsync(() => consumer.Log.Handled.Count > 0, "the message of the handled type is consumed");
        await AssertEmptyAsync("it.type-filter", "all");
        consumer.Log.Handled.Select(d => d.Context.MessageId).Should().Equal(handled.MessageId);
        consumer.Log.Attempts.Should().Be(1, "the skipped types never reach the handler");
        consumer.Inbox.Processed.Should().ContainSingle("a skipped message is not recorded in the inbox");
    }

    [Fact]
    public async Task PoisonMessages_AreDeadLettered_WithoutReachingTheHandler()
    {
        await using var consumer = await ServiceBusConsumerHost.StartAsync("it.poison", "all");
        await using var client = await ServiceBusEmulator.ClientAsync();
        await using var sender = client.CreateSender("it.poison");
        var noGuid = new ServiceBusMessage(new BinaryData([0x01])) { MessageId = "not-a-guid", Subject = Requested, ContentType = _serializer.ContentType };
        var wrongContentType = new ServiceBusMessage(new BinaryData("{}"u8.ToArray()))
        {
            MessageId = Guid.NewGuid().ToString("D"),
            Subject = Requested,
            ContentType = "application/json",
        };

        await sender.SendMessageAsync(noGuid);
        await sender.SendMessageAsync(wrongContentType);

        var deadLettered = await DrainDeadLettersAsync("it.poison", "all", expected: 2);
        deadLettered.Select(m => m.MessageId).Should().BeEquivalentTo(["not-a-guid", wrongContentType.MessageId]);
        deadLettered.Should().OnlyContain(m => m.DeadLetterReason == "PoisonIntegrationMessage");
        consumer.Log.Attempts.Should().Be(0);
        consumer.Inbox.Processed.Should().BeEmpty();
    }

    [Fact]
    public async Task AHandlerFailure_IsAbandoned_AndTheRedeliveredMessageIsHandledOnce()
    {
        var log = new DeliveryLog<AssetMutationBatchRequestedEvent>
        {
            BeforeHandle = (_, _, attempt) => attempt == 1 ? throw new InvalidOperationException("transient") : Task.CompletedTask,
        };
        await using var consumer = await ServiceBusConsumerHost.StartAsync("it.transient", "all", log: log);
        await using var publisher = await PublisherAsync("it.transient");
        var envelope = Envelope(Requested, out _);

        await publisher.PublishAsync(envelope);

        await Eventually.UntilAsync(() => consumer.Log.Handled.Count > 0, "the redelivered message is handled");
        consumer.Log.Attempts.Should().Be(2, "the first delivery failed and was abandoned, the second succeeded");
        consumer.Log.Handled.Select(d => d.Context.MessageId).Should().Equal(envelope.MessageId);
        consumer.Inbox.Processed.Should().ContainSingle("only the successful delivery is recorded");
        await AssertEmptyAsync("it.transient", "all");
    }

    [Fact]
    public async Task AHandlerThatKeepsFailing_IsDeadLetteredByTheBroker_AfterTheSubscriptionsMaxDeliveryCount()
    {
        var log = new DeliveryLog<AssetMutationBatchRequestedEvent>
        {
            BeforeHandle = (_, _, _) => throw new InvalidOperationException("always"),
        };
        await using var consumer = await ServiceBusConsumerHost.StartAsync("it.exhausted", "all", log: log);
        await using var publisher = await PublisherAsync("it.exhausted");
        var envelope = Envelope(Requested, out _);

        await publisher.PublishAsync(envelope);

        var deadLettered = await DrainDeadLettersAsync("it.exhausted", "all", expected: 1);
        deadLettered.Single().MessageId.Should().Be(envelope.MessageId.ToString("D"));
        deadLettered.Single().DeadLetterReason.Should().Be("MaxDeliveryCountExceeded");
        consumer.Log.Attempts.Should().Be(2, "Config.json gives it.exhausted/all a MaxDeliveryCount of 2");
        consumer.Log.Handled.Should().BeEmpty();
        consumer.Inbox.Processed.Should().BeEmpty();
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static async Task<ServiceBusIntegrationEventPublisher> PublisherAsync(string topic) => new(
        Options.Create(new ServiceBusPublisherOptions { ConnectionString = await ServiceBusEmulator.ConnectionStringAsync(), TopicName = topic }),
        new GeoAssetsActivitySource("1.0.0"),
        NullLogger<ServiceBusIntegrationEventPublisher>.Instance);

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

    /// <summary>Receives (and completes) the subscription's dead letters until <paramref name="expected"/> arrived.</summary>
    private static async Task<IReadOnlyList<ServiceBusReceivedMessage>> DrainDeadLettersAsync(string topic, string subscription, int expected)
    {
        await using var client = await ServiceBusEmulator.ClientAsync();
        await using var receiver = client.CreateReceiver(topic, subscription, new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter });
        var received = new List<ServiceBusReceivedMessage>();
        await Eventually.UntilAsync(
            async () =>
            {
                foreach (var message in await receiver.ReceiveMessagesAsync(expected - received.Count, TimeSpan.FromSeconds(1)))
                {
                    received.Add(message);
                    await receiver.CompleteMessageAsync(message);
                }

                return received.Count >= expected;
            },
            $"{expected} message(s) are dead-lettered on {topic}/{subscription}");
        return received;
    }

    /// <summary>The subscription holds no message any more, active or dead-lettered.</summary>
    private static async Task AssertEmptyAsync(string topic, string subscription)
    {
        await using var client = await ServiceBusEmulator.ClientAsync();
        await using var active = client.CreateReceiver(topic, subscription);
        await using var deadLetters = client.CreateReceiver(topic, subscription, new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter });
        await Eventually.UntilAsync(async () => await active.PeekMessageAsync(fromSequenceNumber: 0) is null, $"{topic}/{subscription} has no active message left");
        (await deadLetters.PeekMessageAsync(fromSequenceNumber: 0)).Should().BeNull($"nothing on {topic}/{subscription} was dead-lettered");
    }
}
