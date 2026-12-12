using GeoAssets.FieldService.FieldWork;
using GeoAssets.Shared.Services.Offline;
using GeoAssets.Workflow.Orders;

namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>
/// XD01-651: records a field-work transition on the device, online or not. The transition is applied to the order in
/// the device's store (<see cref="FieldWorkOrderTransitioner.Apply"/>: the field-work graph's edges and its
/// <c>CompletedAt</c> rule), the attributes sent with it are merged in, and it is queued as a
/// <see cref="LocalFieldWorkAction"/> that sync replays through the guarded transition route — where the geofence, safety
/// checklist and photo gates decide. An edge the graph doesn't have is refused here, before anything is stored or queued.
/// A same-status action records answers or measurements without moving the order.
///
/// XD01-653: a FTTH drop-install order is moved by <see cref="FtthDropInstallTransitioner"/> — its graph, the OPM-budget
/// guard and the evidence-photo guard on Activated, as its server route checks them. The attributes are merged in before the
/// move is checked (as both routes do), so the guards see the step's answers; a refused move stores nothing.
/// </summary>
public sealed class FieldWorkActionRecorder(
    ILocalServiceOrderStore orders,
    ILocalFieldWorkActionQueue actions,
    OrderTypeRegistry orderTypes,
    TimeProvider timeProvider)
{
    public async Task<FieldWorkActionRecording> RecordAsync(
        string serviceOrderId,
        string newStatus,
        IReadOnlyDictionary<string, string>? attributes = null,
        double? deviceLongitude = null,
        double? deviceLatitude = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceOrderId);
        ArgumentException.ThrowIfNullOrWhiteSpace(newStatus);

        var order = await orders.GetAsync(serviceOrderId, ct).ConfigureAwait(false);
        if (order is null)
            return FieldWorkActionRecording.Refused($"Order '{serviceOrderId}' is not on this device.");

        var orderType = OrderTypeOf(order);
        if (orderType is null)
            return FieldWorkActionRecording.Refused($"'{order.OrderTypeId}' is not a field-work or FTTH drop-install order type.");

        var from = order.Status;
        var sent = attributes is null ? new Dictionary<string, string>(StringComparer.Ordinal) : new Dictionary<string, string>(attributes, StringComparer.Ordinal);
        var before = new Dictionary<string, string>(order.Attributes, StringComparer.Ordinal);
        foreach (var (key, value) in sent)
            order.Attributes[key] = value;

        try
        {
            if (IsFtth(order))
                FtthDropInstallTransitioner.Transition(order, newStatus, timeProvider, orderType);
            else
                FieldWorkOrderTransitioner.Apply(order, newStatus, timeProvider, orderType);
        }
        catch (InvalidServiceOrderTransitionException ex)
        {
            order.Attributes.Clear();
            foreach (var (key, value) in before)
                order.Attributes[key] = value;
            return FieldWorkActionRecording.Refused($"An order in '{ex.From}' can't move to '{ex.To}'.");
        }

        var action = new LocalFieldWorkAction(
            Guid.NewGuid(),
            await actions.NextSequenceNumberAsync(ct).ConfigureAwait(false),
            order.Id,
            from,
            newStatus,
            sent,
            deviceLongitude,
            deviceLatitude,
            timeProvider.GetUtcNow().UtcDateTime);

        await orders.UpsertAsync(order, ct).ConfigureAwait(false);
        await actions.EnqueueAsync(action, ct).ConfigureAwait(false);
        return FieldWorkActionRecording.Queued(order, action.Id);
    }

    /// <summary>
    /// The order's registered type, else — the device's registry holds the kernel's published types, and FieldService
    /// publishes none — the graph the server enforces: the field-work graph for a field-work order, the FTTH drop-install
    /// graph for a FTTH order.
    /// </summary>
    private OrderType? OrderTypeOf(ServiceOrder order) =>
        orderTypes.Find(order.OrderTypeId)
        ?? (FieldWorkRoutes.IsFieldWorkOrderType(order.OrderTypeId)
            ? FieldWorkWorkflowGraph.BuildOrderType(order.OrderTypeId, order.OrderTypeId)
            : IsFtth(order) ? FtthDropInstallOrderTypes.Create() : null);

    private static bool IsFtth(ServiceOrder order) =>
        string.Equals(order.OrderTypeId, FtthDropInstallOrderTypes.FtthDropInstallId, StringComparison.Ordinal);
}
