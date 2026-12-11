using GeoAssets.Core.Models.Geometry;
using GeoAssets.Workflow.Orders;

namespace GeoAssets.FieldService.FieldWork;

/// <summary>
/// Entry point for moving a <see cref="ServiceOrder"/> through
/// <see cref="FieldWorkWorkflowGraph"/>: validates the edge is structurally legal (via
/// <see cref="ServiceOrderTransitions.IsValid(OrderType?, string, string)"/>), additionally
/// consults <see cref="IFieldWorkTransitionGuard"/> for the two guarded edges, then applies the
/// mutation through <see cref="ServiceOrder.Transition(string, TimeProvider, OrderType?)"/>.
/// Pure domain logic — no infrastructure dependency of its own (a supplied
/// <see cref="IFieldWorkTransitionGuard"/> may have one).
/// </summary>
public static class FieldWorkOrderTransitioner
{
    /// <summary>
    /// Throws <see cref="InvalidServiceOrderTransitionException"/> both for a structurally
    /// illegal edge and for a structurally legal one whose guard rejects it — callers don't need
    /// to distinguish the two to handle the failure.
    ///
    /// <paramref name="devicePoint"/> is required (throws <see cref="ArgumentException"/> if
    /// null) only when the edge being attempted is <see cref="FieldWorkStatus.EnRoute"/> →
    /// <see cref="FieldWorkStatus.OnSite"/> — every other edge ignores it.
    /// </summary>
    public static async Task<ServiceOrder> TransitionAsync(
        ServiceOrder order,
        string newStatus,
        TimeProvider timeProvider,
        OrderType fieldWorkOrderType,
        IFieldWorkTransitionGuard? guard = null,
        GeoPoint? devicePoint = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(fieldWorkOrderType);
        guard ??= NullFieldWorkTransitionGuard.Instance;

        if (IsGuardedEdge(order.Status, newStatus, FieldWorkStatus.EnRoute, FieldWorkStatus.OnSite))
        {
            if (devicePoint is null)
                throw new ArgumentException($"A device point is required for the {FieldWorkStatus.EnRoute} -> {FieldWorkStatus.OnSite} transition.", nameof(devicePoint));

            if (!await guard.CanArriveAsync(order, devicePoint, ct).ConfigureAwait(false))
                throw new InvalidServiceOrderTransitionException(order.Status, newStatus);
        }

        if (IsGuardedEdge(order.Status, newStatus, FieldWorkStatus.OnSite, FieldWorkStatus.InProgress)
            && !await guard.CanStartWorkAsync(order, ct).ConfigureAwait(false))
            throw new InvalidServiceOrderTransitionException(order.Status, newStatus);

        if (IsGuardedEdge(order.Status, newStatus, FieldWorkStatus.InProgress, FieldWorkStatus.Completed)
            && !await guard.CanCompleteAsync(order, ct).ConfigureAwait(false))
            throw new InvalidServiceOrderTransitionException(order.Status, newStatus);

        return Apply(order, newStatus, timeProvider, fieldWorkOrderType);
    }

    /// <summary>
    /// Moves <paramref name="order"/> to <paramref name="newStatus"/> through
    /// <see cref="ServiceOrder.Transition(string, TimeProvider, OrderType?)"/> with the field-work meaning of
    /// <see cref="ServiceOrder.CompletedAt"/> (XD01-640): when the crew finished the work. The graph's success state is
    /// <see cref="FieldWorkStatus.Inspected"/>, so the generic rule would stamp it only at the supervisor's sign-off;
    /// here <see cref="FieldWorkStatus.Completed"/> stamps it, <see cref="FieldWorkStatus.Inspected"/>,
    /// <see cref="FieldWorkStatus.ConflictReview"/> and <see cref="FieldWorkStatus.Cancelled"/> keep it (an order
    /// completed before XD01-640 gets its sign-off time, as before), and a move back before completion — a rejected
    /// review returned to <see cref="FieldWorkStatus.Pending"/> — clears it. A same-state change keeps it. Applies no
    /// guard: <see cref="TransitionAsync"/> is the crew's guarded entry point; the inspection and adjudication paths
    /// call this directly.
    /// </summary>
    public static ServiceOrder Apply(ServiceOrder order, string newStatus, TimeProvider timeProvider, OrderType fieldWorkOrderType)
    {
        ArgumentNullException.ThrowIfNull(order);

        var previousStatus = order.Status;
        var completedAt = order.CompletedAt;
        order.Transition(newStatus, timeProvider, fieldWorkOrderType);

        if (string.Equals(previousStatus, newStatus, StringComparison.Ordinal))
            order.CompletedAt = completedAt;
        else if (string.Equals(newStatus, FieldWorkStatus.Completed, StringComparison.Ordinal))
            order.CompletedAt = order.UpdatedAt;
        else if (newStatus is FieldWorkStatus.Inspected or FieldWorkStatus.ConflictReview or FieldWorkStatus.Cancelled)
            order.CompletedAt = completedAt ?? order.CompletedAt;
        else
            order.CompletedAt = null;

        return order;
    }

    private static bool IsGuardedEdge(string from, string to, string guardedFrom, string guardedTo) =>
        string.Equals(from, guardedFrom, StringComparison.Ordinal) && string.Equals(to, guardedTo, StringComparison.Ordinal);
}
