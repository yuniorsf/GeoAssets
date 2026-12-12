using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Messaging;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.SlaGuard;

namespace GeoAssets.Integrations.Erp.Sap;

/// <summary>
/// Spawns a <see cref="ServiceOrder"/> from an inbound SAP PM work-order notification (XD01-231),
/// deduplicated on <see cref="SapPmOrderSpawnSpec.NotificationId"/> via <see cref="IIdempotentInbox"/>
/// (this ticket's AC2 "idempotency-token deduplication on webhook retry"), resolving
/// <see cref="SapPmOrderSpawnSpec.FunctionalLocation"/> to a <c>geo_entity</c> as the order's organization sees it,
/// through <see cref="IOrganizationScopedGeoCoreClient"/> (XD01-658: the host reads the kernel as its ServiceCaller,
/// which the kernel's unscoped feature read refuses), and attaching the statutory SLA deadline via
/// <see cref="SlaGuardEngine"/> before persisting.
/// </summary>
public sealed class SapPmOrderSpawnService(
    IServiceOrderWriter serviceOrders,
    IOrganizationScopedGeoCoreClient geoCore,
    IIdempotentInbox idempotentInbox,
    SlaGuardEngine slaGuard,
    TimeProvider timeProvider)
{
    private const string ConsumerName = "SapPmWorkOrderWebhook";
    private const string MessageType = "SapPmWorkOrderNotification";
    private static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(7);

    public async Task<SapPmOrderSpawnResult> SpawnFromNotificationAsync(
        SapPmOrderSpawnSpec spec, string orderTypeId, Guid organizationId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentException.ThrowIfNullOrEmpty(orderTypeId);

        if (await idempotentInbox.HasProcessedAsync(spec.NotificationId, ConsumerName, ct).ConfigureAwait(false))
            return new SapPmOrderSpawnResult(Order: null, AlreadyProcessed: true);

        // Resolve-then-persist-then-record, deliberately in that order: recording the
        // idempotency token only after a fully successful spawn means a webhook retry following
        // a FunctionalLocation-resolution failure (e.g. SAP sent a notification before the
        // geo_entity existed, or it existed under the wrong id) can still succeed once the
        // underlying data is fixed, instead of being permanently stuck "already processed" for a
        // notification that never actually spawned anything. This narrows, but doesn't fully
        // close, the race between two truly concurrent deliveries of the same NotificationId — a
        // storage-agnostic IServiceOrderWriter/IIdempotentInbox pair (this service deliberately
        // has no direct EF dependency, unlike InspectionCommitService) can't share one atomic
        // transaction the way a single EF-backed consumer could.
        var feature = await geoCore.GetFeatureAsync(organizationId, spec.FunctionalLocation, ct).ConfigureAwait(false)
            ?? throw new SapPmFunctionalLocationNotFoundException(spec.FunctionalLocation);

        var order = new ServiceOrder
        {
            OrderTypeId = orderTypeId,
            Title = spec.ShortText,
            Status = ServiceOrderStatus.Pending,
            CreatedBy = "sap-pm-webhook",
            CreatedAt = timeProvider.GetUtcNow().UtcDateTime,
            OrganizationId = organizationId,
            FeatureIds = [feature.Id],
            Attributes = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [SapPmOrderAttributes.FunctionalLocationKey] = spec.FunctionalLocation,
                [SapPmOrderAttributes.OrderNumberKey] = spec.OrderNumber,
                [SapPmOrderAttributes.NotificationIdKey] = spec.NotificationId.ToString(),
            },
        };

        slaGuard.AttachDeadline(order, spec.ServiceCategory, spec.TerritorialSetting, timeProvider);

        await serviceOrders.AddAsync(order, ct).ConfigureAwait(false);
        await idempotentInbox.TryRecordProcessedAsync(spec.NotificationId, ConsumerName, MessageType, RetentionPeriod, ct).ConfigureAwait(false);
        return new SapPmOrderSpawnResult(order, AlreadyProcessed: false);
    }
}
