using GeoAssets.Workflow.Messaging.Testing;
using Xunit;
using Xunit.Abstractions;

namespace GeoAssets.Workflow.Messaging.ServiceBus.Tests.Live;

/// <summary>
/// The workflow pipeline over the Service Bus Emulator (XD01-527): a staged outbox row reaches a chassis-registered broker
/// consumer (<see cref="OutboxDispatchScenario"/>), and the approval saga runs between the kernel and the NeutralOperator
/// host — two hosts, two databases on the shared PostGIS server, nothing in process between them — through its happy path
/// and its compensation-conflict path (<see cref="SagaScenario"/>).
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Messaging")]
public sealed class ServiceBusSagaAndOutboxTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly ServiceBusSagaBroker _broker = new();

    public async Task InitializeAsync()
    {
        await ServiceBusEmulator.ConnectionStringAsync();
        output.WriteLine($"Service Bus Emulator ({ServiceBusEmulator.Image}) startup: {ServiceBusEmulator.StartupTime.TotalSeconds:0.00} s");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task AStagedOutboxRow_IsPublishedByTheRelay_AndConsumedThroughTheChassisConsumer() =>
        await OutboxDispatchScenario.StagedRowReachesTheConsumerAsync(ServiceBusSagaBroker.Settings(
            await ServiceBusEmulator.ConnectionStringAsync(), "it.outbox", (OutboxDispatchScenario.ConsumerKey, "probe")));

    [Fact]
    public Task OccupancyApplySaga_KernelAppliesTheBatch_OverServiceBus_AndTheOrderIsApproved() =>
        SagaScenario.ApprovalAppliedByTheKernelAsync(_broker);

    [Fact]
    public Task OccupancyApplySaga_KernelRejectsAfterALaterChange_OverServiceBus_CompensatesWhatItCan_AndCountsTheConflict() =>
        SagaScenario.RejectionAfterALaterChangeCompensatesWhatItCanAsync(_broker);
}
