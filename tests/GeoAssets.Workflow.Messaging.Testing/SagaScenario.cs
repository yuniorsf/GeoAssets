using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using FluentAssertions;
using GeoAssets.Core.Messaging;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Infrastructure.Observability;
using GeoAssets.NeutralOperator.Application.Occupancy;
using GeoAssets.NeutralOperator.Application.Occupancy.Saga;
using GeoAssets.NeutralOperator.Application.SharedUse;
using GeoAssets.NeutralOperator.Domain;
using GeoAssets.NeutralOperator.Domain.Occupancy;
using GeoAssets.Server;
using GeoAssets.Testing.Postgres;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Rules;
using GeoAssets.Workflow.TestKit;

namespace GeoAssets.Workflow.Messaging.Testing;

/// <summary>
/// The approval saga (XD01-383/XD01-392) end to end over a live broker (XD01-527): the NeutralOperator host approves an
/// order and its outbox relay publishes the <see cref="IntegrationEventTypes.AssetMutationBatchRequestedV1"/> batch to the
/// broker; the kernel host's broker consumer applies it to the catalog (or rejects it) and its relay publishes the answer;
/// the NeutralOperator host's broker consumers finalize or compensate the approval. Two hosts, two databases, one broker
/// channel — nothing in process between them. Each suite runs these over its own broker (<see cref="ISagaBroker"/>).
/// </summary>
public static class SagaScenario
{
    public const string OwnersPole = "saga-pole-owner";
    public const string SecondPole = "saga-pole-second";
    public const string PoleType = "00000000-0000-0000-0000-000000000004";

    /// <summary>The catalog instance both hosts address the batches to (<c>GeoAssets:Catalog:InstanceId</c>).</summary>
    public const string CatalogInstanceId = "broker-e2e-catalog";

    /// <summary>The counter a compensation that left a pole untouched increments (XD01-392).</summary>
    public const string CompensationConflictsInstrument = "geoassets.saga.apply.compensation_conflicts";

    public static readonly Guid Owner = new("a3a3a3a3-0000-4000-8000-000000000527");
    public static readonly Guid Other = new("a4a4a4a4-0000-4000-8000-000000000527");
    public static readonly Guid Occupant = new("a5a5a5a5-0000-4000-8000-000000000527");
    public static readonly DateTime SeedTime = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    public static readonly WorkflowPrincipal Approver = new("approver-1", Owner.ToString(), ["Supervisor"], [], []);

    private const string Requested = IntegrationEventTypes.AssetMutationBatchRequestedV1;
    private const string Applied = IntegrationEventTypes.AssetMutationBatchAppliedV1;
    private const string Rejected = IntegrationEventTypes.AssetMutationBatchRejectedV1;

    /// <summary>
    /// Happy path: the approval is pending until the kernel — reached only through the broker — applied the batch to its
    /// catalog exactly once; its Applied answer then moves the order to its approved status and commits the change sets.
    /// </summary>
    public static async Task ApprovalAppliedByTheKernelAsync(ISagaBroker broker)
    {
        ArgumentNullException.ThrowIfNull(broker);

        var channel = await broker.OpenChannelAsync("happy");
        await using var databases = await SagaDatabases.CreateSagaSetAsync();
        var kernelDb = databases.ConnectionString(GeoAssetsDatabases.Kernel);
        var neutralOperatorDb = databases.ConnectionString(GeoAssetsDatabases.NeutralOperator);
        await KernelSagaHost.SeedCatalogAsync(kernelDb, [KernelSagaHost.Pole(OwnersPole, Owner, PoleType, 0.01)]);

        await using var kernel = await KernelSagaHost.StartAsync(kernelDb, channel.Kernel);
        await using var neutralOperator = await NeutralOperatorSagaHost.StartAsync(neutralOperatorDb, channel.NeutralOperator);
        var order = NewOrderId();
        await neutralOperator.SeedOrderAsync(order, [OwnersPole]);
        await neutralOperator.StageAsync(order, OwnersPole, Add(1));

        var approval = await neutralOperator.ApproveAsync(order);

        approval.AwaitingApply.Should().BeTrue("the kernel applies the batch asynchronously, over the broker");
        await Eventually.UntilAsync(
            async () => (await neutralOperator.SagaAsync(order))?.State == OccupancyApplySagaState.Committed,
            "the saga is committed by the kernel's Applied answer");

        var saga = (await neutralOperator.SagaAsync(order))!;
        approval.AssetMutationBatchId.Should().Be(saga.BatchId);
        var approved = await neutralOperator.OrderAsync(order);
        approved.Status.Should().Be(SharedUseOrderTypes.ApprovedStateKey);
        approved.Attributes.Should().Contain(OccupancyApplySagaAttributes.StateKey, OccupancyApplySagaAttributes.Applied);
        (await neutralOperator.SetsAsync(order)).Should().ContainSingle().Which.Status.Should().Be(OccupancyChangeSetStatus.Committed);

        (await SagaDatabaseProbe.AppliedBatchesAsync(kernelDb)).Should().Be(1, "the kernel applied the batch exactly once");
        var pole = await KernelSagaHost.CatalogFeatureAsync(kernelDb, Owner, OwnersPole);
        pole!.Properties.CustomAttributes.Should().Contain(OccupancyAssetAttributes.ClassKey, "Low", "the owner's catalog carries the approved occupancy");
        (await SagaDatabaseProbe.InboxRecordsAsync(kernelDb, AssetMutationBatchApplyHandler.ConsumerName)).Should().Be(1);
        (await SagaDatabaseProbe.InboxRecordsAsync(neutralOperatorDb, OccupancyApplySagaService.AppliedConsumerName)).Should().Be(1);
        (await SagaDatabaseProbe.OutboxStatusesAsync(neutralOperatorDb, Requested)).Should().Equal(OutboxMessageStatus.Dispatched);
        (await SagaDatabaseProbe.OutboxStatusesAsync(kernelDb, Applied)).Should().Equal(OutboxMessageStatus.Dispatched);
        (await SagaDatabaseProbe.OutboxStatusesAsync(kernelDb, Rejected)).Should().BeEmpty();
    }

    /// <summary>
    /// Compensation conflict (XD01-392): the kernel is down when the approval's batch reaches the broker, and another order
    /// rewrites one of the approved poles meanwhile. When the kernel comes back it rejects the batch (the poles are not in its
    /// catalog); the rejection reaches the saga over the broker, which restores the pole nobody else wrote, keeps the later
    /// change on the other — named in <c>UnrestoredFeatureIdsJson</c> and the order — ends <see cref="OccupancyApplySagaState.Reverted"/>
    /// and counts one <see cref="CompensationConflictsInstrument"/>.
    /// </summary>
    public static async Task RejectionAfterALaterChangeCompensatesWhatItCanAsync(ISagaBroker broker)
    {
        ArgumentNullException.ThrowIfNull(broker);

        var channel = await broker.OpenChannelAsync("conflict");
        await using var databases = await SagaDatabases.CreateSagaSetAsync();
        var kernelDb = databases.ConnectionString(GeoAssetsDatabases.Kernel);
        var neutralOperatorDb = databases.ConnectionString(GeoAssetsDatabases.NeutralOperator);
        // Neither of the order's poles is in the kernel's catalog: it cannot apply the batch (a rejection).
        await KernelSagaHost.SeedCatalogAsync(kernelDb, [KernelSagaHost.Pole("saga-pole-other", Other, PoleType, 0.02)]);

        await using var neutralOperator = await NeutralOperatorSagaHost.StartAsync(neutralOperatorDb, channel.NeutralOperator);
        using var conflicts = new CounterRecorder(neutralOperator.MeterVersion, CompensationConflictsInstrument);
        var order = NewOrderId();
        await neutralOperator.SeedOrderAsync(order, [OwnersPole, SecondPole]);
        var baseline = new PoleOccupancyEntryBuilder().ForPole(OwnersPole).OwnedBy(Owner).OnSlot(1).OccupiedBy(Occupant).Build();
        await neutralOperator.OccupyAsync(OwnersPole, baseline);
        await neutralOperator.StageAsync(order, OwnersPole, Add(2));
        await neutralOperator.StageAsync(order, SecondPole, Add(1));
        (await neutralOperator.ApproveAsync(order)).AwaitingApply.Should().BeTrue();
        var approved = (await neutralOperator.OccupancyAsync(OwnersPole))!;

        // The batch is on the broker; the kernel, down, has not answered.
        await Eventually.UntilAsync(
            async () => (await SagaDatabaseProbe.OutboxStatusesAsync(neutralOperatorDb, Requested)).SequenceEqual([OutboxMessageStatus.Dispatched]),
            "the NeutralOperator relay published the batch to the broker");
        (await neutralOperator.SagaAsync(order))!.State.Should().Be(OccupancyApplySagaState.Pending);

        // Another order's commit rewrites the shared pole before the kernel's answer arrives.
        var later = new PoleOccupancyEntryBuilder().ForPole(OwnersPole).OwnedBy(Owner).OnSlot(3).OccupiedBy(Other).Build();
        var rewritten = await neutralOperator.OccupyAsync(OwnersPole, [.. approved.Entries, later]);
        rewritten.Version.Should().BeGreaterThan(approved.Version);

        // The kernel comes back and reads the batch the broker kept for it.
        await using var kernel = await KernelSagaHost.StartAsync(kernelDb, channel.Kernel);
        await Eventually.UntilAsync(
            async () => (await neutralOperator.SagaAsync(order))?.State == OccupancyApplySagaState.Reverted,
            "the saga is reverted by the kernel's Rejected answer");
        await Eventually.UntilAsync(() => conflicts.Total > 0, "the compensation conflict is counted");

        var saga = (await neutralOperator.SagaAsync(order))!;
        saga.ReasonCode.Should().Be(AssetMutationBatchRejectionCodes.FeatureNotFound);
        saga.UnrestoredFeatureIds.Should().Equal(OwnersPole);
        var shared = (await neutralOperator.OccupancyAsync(OwnersPole))!;
        shared.Version.Should().Be(rewritten.Version, "the compensation did not touch the pole the later change wrote");
        shared.Entries.Should().BeEquivalentTo(rewritten.Entries, "the later change's occupancy is kept");
        (await neutralOperator.OccupancyAsync(SecondPole))!.Entries.Should().BeEmpty("the pole nobody else wrote is back at its baseline");
        (await neutralOperator.SetsAsync(order)).Should().HaveCount(2).And.OnlyContain(set => set.Status == OccupancyChangeSetStatus.Reverted);
        var reverted = await neutralOperator.OrderAsync(order);
        reverted.Status.Should().Be(ServiceOrderStatus.Completed, "the order stays at its status before the approval");
        reverted.Attributes.Should().Contain(OccupancyApplySagaAttributes.StateKey, OccupancyApplySagaAttributes.Reverted)
            .And.Contain(OccupancyApplySagaAttributes.UnrestoredKey, OwnersPole);

        conflicts.Measurements.Should().ContainSingle("one reverted saga left one pole untouched")
            .Which.Should().Be((1L, SharedUseOrderTypes.PoleWorkId));
        (await SagaDatabaseProbe.AppliedBatchesAsync(kernelDb)).Should().Be(0);
        (await SagaDatabaseProbe.InboxRecordsAsync(kernelDb, AssetMutationBatchApplyHandler.ConsumerName)).Should().Be(1);
        (await SagaDatabaseProbe.InboxRecordsAsync(neutralOperatorDb, OccupancyApplySagaService.RejectedConsumerName)).Should().Be(1);
        await Eventually.UntilAsync(
            async () => (await SagaDatabaseProbe.OutboxStatusesAsync(kernelDb, Rejected)).SequenceEqual([OutboxMessageStatus.Dispatched]),
            "the kernel's Rejected answer is marked dispatched");
        (await SagaDatabaseProbe.OutboxStatusesAsync(kernelDb, Applied)).Should().BeEmpty();
    }

    /// <summary>The settings every host of a scenario shares besides its broker's: the catalog instance the batches are addressed to.</summary>
    public static Dictionary<string, string?> BaseSettings() => new(StringComparer.Ordinal)
    {
        ["GeoAssets:Catalog:InstanceId"] = CatalogInstanceId,
    };

    public static OccupancyChange Add(int slot) => new()
    {
        Kind = OccupancyChangeKind.Add,
        SlotIndex = slot,
        EntryId = Guid.NewGuid(),
        Status = PoleAttachmentOccupantStatus.AuthorizedContracted,
        OccupantOrganizationId = Occupant,
        OperatorCnpj = "98.765.432/0001-10",
        CableDiameterMm = 9.5m,
        CableLoadDaN = 80m,
    };

    private static string NewOrderId() => $"saga-{Guid.NewGuid():N}"[..17];

    /// <summary>The measurements of one counter of one <see cref="GeoAssetsMeter"/> (by its unique version), with their <c>order.type</c> tag.</summary>
    private sealed class CounterRecorder : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly ConcurrentQueue<(long Value, string? OrderType)> _measurements = new();

        public CounterRecorder(string meterVersion, string instrumentName)
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (string.Equals(instrument.Meter.Name, GeoAssetsMeter.MeterName, StringComparison.Ordinal)
                    && string.Equals(instrument.Meter.Version, meterVersion, StringComparison.Ordinal)
                    && string.Equals(instrument.Name, instrumentName, StringComparison.Ordinal))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
            {
                string? orderType = null;
                foreach (var tag in tags)
                {
                    if (string.Equals(tag.Key, "order.type", StringComparison.Ordinal)) orderType = tag.Value as string;
                }

                _measurements.Enqueue((value, orderType));
            });
            _listener.Start();
        }

        public IReadOnlyList<(long Value, string? OrderType)> Measurements => [.. _measurements];

        public long Total => _measurements.Sum(m => m.Value);

        public void Dispose() => _listener.Dispose();
    }
}
