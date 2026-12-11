using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Identity.Authentication;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GeoAssets.FieldService.Server;

/// <summary>
/// Maps the crew-facing field-work transition endpoint (XD01-295) — the missing host-level
/// surface for <c>FieldWorkOrderTransitioner</c>/<c>CompositeFieldWorkTransitionGuard</c>
/// (XD01-220/221/222/246), which already implement the full guarded state machine (geofence
/// arrival, digital APR safety checklist, before/during/after photo-evidence gating) but had
/// zero host-layer wiring anywhere in the repo before this ticket. This file adds nothing to
/// those guards' own enforcement (already covered end-to-end by
/// <c>FieldWorkOrderTransitionerTests</c>/<c>CompositeFieldWorkTransitionGuardTests</c>/
/// <c>PhotoGatingEndToEndTests</c>/<c>StartExecutionSafetyGateEndToEndTests</c>) — only the thin
/// HTTP façade and its tenant/concurrency/error mapping, same scope as
/// <see cref="FieldWorkInspectionRestApiExtensions"/> for the one edge that already had a host
/// surface.
///
/// Deliberately refuses <see cref="FieldWorkStatus.Inspected"/> and
/// <see cref="FieldWorkStatus.ConflictReview"/> as a requested <c>NewStatus</c> — those are
/// supervisor sign-off (<see cref="FieldWorkInspectionRestApiExtensions"/>, which additionally
/// posts US ledger lines and stages the Core GIS outbox event atomically) and reviewer
/// adjudication respectively, neither of which this generic crew-side endpoint should be able to
/// produce as a side effect of an ordinary structurally-legal transition.
///
/// Core outage (XD01-386): the geofence is checked against the core's API; when the core can't be
/// reached the arrival is refused (fail closed, never allowed) with a <c>503</c>
/// <c>geocore.unavailable</c> problem so the crew retries.
///
/// Audit (XD01-640): every applied transition also appends one entry to the order's action log — who (the caller's
/// object id), the edge's action (<see cref="WorkflowTransition.TriggerAction"/>, else <see cref="OrderAction.Execute"/>),
/// "from → to" as its comment, the new status as its <see cref="OrderActionLog.ResultingStatus"/>, and when — in the same
/// transaction as the status change, as the chassis' action route records a transition; a refused transition writes
/// neither. <see cref="ServiceOrder.CompletedAt"/> follows <see cref="FieldWorkOrderTransitioner.Apply"/>.
///
/// Tenant boundary: same "cross-tenant id looks like 404, not 403" convention as
/// <see cref="FieldWorkInspectionRestApiExtensions"/>/<see cref="FieldServiceSyncRestApiExtensions"/>.
///
/// Known adjacent gap, deliberately not fixed here: <see cref="FieldServiceSyncRestApiExtensions"/>'s
/// generic mobile-sync push endpoint can still set <c>IServiceOrder.Status</c> directly for any
/// structurally-legal edge (its underlying <c>ValidatingServiceOrderRepository.UpdateAsync</c>
/// only checks <c>ServiceOrderTransitions.IsValid</c>, never <see cref="IFieldWorkTransitionGuard"/>)
/// — a client could still bypass the geofence/safety/photo gates via that route today. This
/// ticket's job was adding the missing guarded surface, not auditing or hardening the
/// pre-existing unguarded one; flagging for a follow-up ticket rather than silently changing
/// Push's behavior, which other order types may rely on.
/// </summary>
internal static class FieldWorkTransitionRestApiExtensions
{
    public static IEndpointRouteBuilder MapFieldWorkTransitionApi(
        this IEndpointRouteBuilder routes,
        string prefix = "/api/field-service/orders")
    {
        routes.MapPost($"{prefix}/{{serviceOrderId}}/field-work-transition", HandleAsync)
        .WithName("AttemptFieldWorkTransition")
        .WithSummary("Attempts to advance a field-work order to a new status, enforcing the geofence/safety-checklist/photo-evidence gates for the three edges that carry one.")
        .Produces<FieldWorkTransitionResponse>()
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict)
        .Produces(StatusCodes.Status500InternalServerError)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return routes;
    }

    private static async Task<IResult> HandleAsync(
        string serviceOrderId,
        FieldWorkTransitionRequest request,
        IServiceOrderRepository serviceOrders,
        ITenantContext tenantContext,
        OrderTypeRegistry orderTypeRegistry,
        IFieldWorkTransitionGuard guard,
        ICurrentUserAccessor currentUserAccessor,
        ServiceOrderDbContext db,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        if (string.Equals(request.NewStatus, FieldWorkStatus.Inspected, StringComparison.Ordinal)
            || string.Equals(request.NewStatus, FieldWorkStatus.ConflictReview, StringComparison.Ordinal))
        {
            return Results.BadRequest(
                $"'{request.NewStatus}' is not attemptable through this endpoint — use the supervisor sign-off endpoint (/api/field-service/orders/{{id}}/inspect) or reviewer adjudication instead.");
        }

        var performedBy = (await currentUserAccessor.GetCurrentUserAsync(ct).ConfigureAwait(false))?.ExternalObjectId;
        if (string.IsNullOrEmpty(performedBy))
            return Results.Unauthorized();

        var existing = await serviceOrders.GetByIdAsync(serviceOrderId, ct).ConfigureAwait(false);
        if (existing is null || existing.OrganizationId != tenantContext.CurrentOrganizationId)
            return Results.NotFound();

        if (existing is not ServiceOrder order)
            return Results.Problem($"Expected a {nameof(ServiceOrder)} instance, got {existing.GetType().Name}.", statusCode: StatusCodes.Status500InternalServerError);

        var fieldWorkOrderType = orderTypeRegistry.Find(order.OrderTypeId);
        if (fieldWorkOrderType is null)
            return Results.BadRequest($"OrderType '{order.OrderTypeId}' is not registered.");

        var devicePoint = MergeRequest(order, request);
        var from = order.Status;
        try
        {
            var transitioned = await FieldWorkOrderTransitioner.TransitionAsync(
                order, request.NewStatus, timeProvider, fieldWorkOrderType, guard, devicePoint, ct).ConfigureAwait(false);

            var entry = EntryOf(fieldWorkOrderType, from, transitioned, performedBy, timeProvider);
            var saved = await SaveAsync(serviceOrders, db, transitioned, request.RowVersion, entry, ct).ConfigureAwait(false);

            return Results.Ok(FieldWorkTransitionResponse.FromDomain(saved));
        }
        catch (ArgumentException ex)
        {
            return Results.BadRequest(ex.Message);
        }
        catch (InvalidServiceOrderTransitionException ex)
        {
            return Results.BadRequest(
                $"Transition from '{ex.From}' to '{ex.To}' was rejected — either not a structurally legal edge, or a required gate (geofence arrival, safety checklist, or photo evidence) was not satisfied.");
        }
        catch (ServiceOrderConcurrencyException)
        {
            return Results.Conflict("This order was modified by another writer since it was last read. Reload and retry.");
        }
        catch (KeyNotFoundException)
        {
            return Results.NotFound();
        }
        catch (GeoCoreUnavailableException ex)
        {
            return GeoCoreUnavailableProblem.From(ex);
        }
    }

    /// <summary>
    /// Saves <paramref name="transitioned"/> under the caller's <paramref name="rowVersion"/> and appends
    /// <paramref name="entry"/> to its action log in one transaction (XD01-640), then answers the saved order: the save
    /// gives the row a new RowVersion that UpdateAsync doesn't hand back, and the caller's next transition must present
    /// that one (XD01-622). The entry's resulting status is the one just saved, so its append is a same-state change.
    /// </summary>
    private static async Task<ServiceOrder> SaveAsync(
        IServiceOrderRepository serviceOrders, ServiceOrderDbContext db, ServiceOrder transitioned, byte[] rowVersion,
        OrderActionLog entry, CancellationToken ct)
    {
        var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await serviceOrders.UpdateAsync(CopyWithRowVersion(transitioned, rowVersion), ct).ConfigureAwait(false);
            await serviceOrders.AppendActionAsync(transitioned.Id, entry, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }

        // Two writes of one row: answer the RowVersion the database holds, not the one a tracked entity last read back.
        db.ChangeTracker.Clear();
        return await serviceOrders.GetByIdAsync(transitioned.Id, ct).ConfigureAwait(false) as ServiceOrder
            ?? throw new KeyNotFoundException($"ServiceOrder '{transitioned.Id}' not found after its transition.");
    }

    /// <summary>Merges the request's attributes into <paramref name="order"/> and answers its device point, if any.</summary>
    private static GeoPoint? MergeRequest(ServiceOrder order, FieldWorkTransitionRequest request)
    {
        if (request.Attributes is { Count: > 0 })
        {
            foreach (var (key, value) in request.Attributes)
                order.Attributes[key] = value;
        }

        return request.DeviceLongitude is { } lon && request.DeviceLatitude is { } lat ? new GeoPoint(lon, lat) : null;
    }

    /// <summary>The action-log entry of the applied <paramref name="from"/> → new-status transition (XD01-640).</summary>
    private static OrderActionLog EntryOf(
        OrderType orderType, string from, ServiceOrder transitioned, string performedBy, TimeProvider timeProvider) =>
        new(ActionOf(orderType, from, transitioned.Status), performedBy,
            transitioned.UpdatedAt ?? timeProvider.GetUtcNow().UtcDateTime,
            Comment: $"{from} → {transitioned.Status}", ResultingStatus: transitioned.Status);

    /// <summary>The action the graph tags the <paramref name="from"/> → <paramref name="to"/> edge with, else Execute.</summary>
    private static OrderAction ActionOf(OrderType orderType, string from, string to) =>
        orderType.Transitions.FirstOrDefault(t =>
            string.Equals(t.FromStateKey, from, StringComparison.Ordinal) && string.Equals(t.ToStateKey, to, StringComparison.Ordinal))
            ?.TriggerAction ?? OrderAction.Execute;

    private static ServiceOrder CopyWithRowVersion(ServiceOrder source, byte[] rowVersion) => new()
    {
        Id = source.Id,
        RowVersion = rowVersion,
        Title = source.Title,
        Description = source.Description,
        OrderTypeId = source.OrderTypeId,
        Status = source.Status,
        Priority = source.Priority,
        CreatedBy = source.CreatedBy,
        AssignedTo = source.AssignedTo,
        OrganizationId = source.OrganizationId,
        CreatedAt = source.CreatedAt,
        UpdatedAt = source.UpdatedAt,
        ScheduledAt = source.ScheduledAt,
        CompletedAt = source.CompletedAt,
        Attributes = source.Attributes,
        Features = source.Features,
        SelectionSpec = source.SelectionSpec,
        FeatureIds = source.FeatureIds,
        ParentOrderId = source.ParentOrderId,
    };
}
