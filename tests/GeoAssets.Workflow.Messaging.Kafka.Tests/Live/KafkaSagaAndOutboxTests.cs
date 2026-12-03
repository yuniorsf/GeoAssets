using GeoAssets.Workflow.Messaging.Testing;
using Xunit;
using Xunit.Abstractions;

namespace GeoAssets.Workflow.Messaging.Kafka.Tests.Live;

/// <summary>
/// The workflow pipeline over the live Kafka broker (XD01-527): a staged outbox row reaches a chassis-registered broker
/// consumer (<see cref="OutboxDispatchScenario"/>), and the approval saga runs between the kernel and the NeutralOperator
/// host — two hosts, two databases on the shared PostGIS server, nothing in process between them — through its happy path
/// and its compensation-conflict path (<see cref="SagaScenario"/>).
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Messaging")]
public sealed class KafkaSagaAndOutboxTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly KafkaSagaBroker _broker = new();
    private readonly List<string> _topics = [];

    public async Task InitializeAsync()
    {
        await KafkaBroker.BootstrapServersAsync();
        output.WriteLine($"Kafka container ({KafkaBroker.Image}) startup: {KafkaBroker.StartupTime.TotalSeconds:0.00} s");
    }

    public async Task DisposeAsync()
    {
        await _broker.DeleteTopicsAsync();
        await KafkaBroker.DeleteTopicsAsync([.. _topics]);
    }

    [Fact]
    public async Task AStagedOutboxRow_IsPublishedByTheRelay_AndConsumedThroughTheChassisConsumer()
    {
        var topic = await KafkaBroker.CreateTopicAsync("outbox");
        _topics.Add(topic);

        await OutboxDispatchScenario.StagedRowReachesTheConsumerAsync(
            KafkaSagaBroker.Settings(await KafkaBroker.BootstrapServersAsync(), topic, $"outbox-{Guid.NewGuid():N}"));
    }

    [Fact]
    public Task OccupancyApplySaga_KernelAppliesTheBatch_OverKafka_AndTheOrderIsApproved() =>
        SagaScenario.ApprovalAppliedByTheKernelAsync(_broker);

    [Fact]
    public Task OccupancyApplySaga_KernelRejectsAfterALaterChange_OverKafka_CompensatesWhatItCan_AndCountsTheConflict() =>
        SagaScenario.RejectionAfterALaterChangeCompensatesWhatItCanAsync(_broker);
}
