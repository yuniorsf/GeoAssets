using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.FieldService.Contractors;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Identity.Authentication;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Persistence;
using Microsoft.AspNetCore.Mvc;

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
/// Contractors (XD01-641): an order of another organization is reachable when the caller's mirrored grant lets it take the
/// edge's action on it (<see cref="FieldServiceCrossOrganizationAccess.MayTakeActionAsync"/>) — the contractor's
/// technician on an order its distributor dispatched to it (<see cref="FieldWorkContractorDispatchRestApiExtensions"/>);
/// anything else of another organization is 404.
///
/// Offline replay (XD01-651): a request may carry an <c>IdempotencyKey</c> (the device's queued action id), stored on the
/// order as <see cref="LastActionKeyAttribute"/> with the transition. A request repeating the key the order last applied
/// is answered 200 with the order as it is and <c>Duplicate: true</c>, before any RowVersion check — the device's replay
/// of an action whose answer it never got changes nothing. The device replays one order's actions in order, so the last
/// key is the only one a lost answer can repeat.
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
    /// <summary>The order attribute holding the idempotency key of the last action applied through this route.</summary>
    public const string LastActionKeyAttribute = "lastFieldWorkActionKey";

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
        [FromServices] FieldServiceCrossOrganizationAccess access,
        OrderTypeRegistry orderTypeRegistry,
        IFieldWorkTransitionGuard guard,
        IOrderUsCatalogCodes catalog,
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
        var fieldWorkOrderType = existing is null ? null : orderTypeRegistry.Find(existing.OrderTypeId);
        if (existing is null || !await access.MayTakeActionAsync(
                existing, FieldServiceCrossOrganizationAccess.PushedAction(fieldWorkOrderType, existing.Status, request.NewStatus), ct).ConfigureAwait(false))
            return Results.NotFound();

        if (existing is not ServiceOrder order)
            return Results.Problem($"Expected a {nameof(ServiceOrder)} instance, got {existing.GetType().Name}.", statusCode: StatusCodes.Status500InternalServerError);

        if (fieldWorkOrderType is null)
            return Results.BadRequest($"OrderType '{order.OrderTypeId}' is not registered.");

        if (await AnsweredBeforeMergingAsync(order, request, catalog, timeProvider, ct).ConfigureAwait(false) is { } answered)
            return answered;

        var devicePoint = MergeRequest(order, request);
        var from = order.Status;
        try
        {
            var transitioned = await FieldWorkOrderTransitioner.TransitionAsync(
                order, request.NewStatus, timeProvider, fieldWorkOrderType, guard, devicePoint, ct).ConfigureAwait(false);

            var entry = EntryOf(fieldWorkOrderType, from, transitioned, performedBy, timeProvider);
            var saved = await FieldWorkOrderWrites.SaveWithActionAsync(serviceOrders, db, transitioned, request.RowVersion, entry, ct).ConfigureAwait(false);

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
    /// A replay of the last action (a duplicate, XD01-651) or refused BoQ lines (XD01-673, and since XD01-674 a code not in
    /// effect today in the order organization's US catalog — <see cref="IOrderUsCatalogCodes"/>); <c>null</c> = go on.
    /// </summary>
    private static async Task<IResult?> AnsweredBeforeMergingAsync(
        ServiceOrder order, FieldWorkTransitionRequest request, IOrderUsCatalogCodes catalog, TimeProvider timeProvider, CancellationToken ct)
    {
        if (IsReplayOfLastAction(order, request))
            return Results.Ok(FieldWorkTransitionResponse.FromDomain(order) with { Duplicate = true });

        if (BoqLinesRefusal(order, request) is { } refusal)
            return Results.BadRequest(refusal);

        return await UnknownItemCodesRefusalAsync(order, request, catalog, timeProvider, ct).ConfigureAwait(false) is { } unknown
            ? Results.BadRequest(unknown)
            : null;
    }

    /// <summary>
    /// XD01-674: why acceptable BoQ lines still can't be taken — the item codes of theirs that are not in effect today in
    /// the order organization's US catalog, named — or <c>null</c> when the request carries none or every code is known.
    /// </summary>
    private static async Task<string?> UnknownItemCodesRefusalAsync(
        ServiceOrder order, FieldWorkTransitionRequest request, IOrderUsCatalogCodes catalog, TimeProvider timeProvider, CancellationToken ct)
    {
        if (request.Attributes is null || !request.Attributes.ContainsKey(ServiceOrderBoqAttributes.BoqLinesKey))
            return null;

        var codes = FieldWorkBoqLines.Read(request.Attributes).Select(line => line.ItemCode).ToList();
        var unknown = await catalog.FindUnknownAsync(order.Id, order.OrganizationId, codes, timeProvider.GetUtcNow().UtcDateTime, ct)
            .ConfigureAwait(false);
        return unknown.Count == 0
            ? null
            : $"BoQ item code(s) not in this order's US catalog: {string.Join(", ", unknown)}.";
    }

    /// <summary>
    /// XD01-673: why the request's BoQ lines (<see cref="ServiceOrderBoqAttributes.BoqLinesKey"/>) can't be taken, or
    /// <c>null</c> when it carries none or acceptable ones — recorded only while the work is in progress, and only as
    /// <see cref="FieldWorkBoqLines.Validate"/> accepts them (an unreadable value would otherwise fail the photo gate).
    /// </summary>
    private static string? BoqLinesRefusal(ServiceOrder order, FieldWorkTransitionRequest request)
    {
        if (request.Attributes is null || !request.Attributes.TryGetValue(ServiceOrderBoqAttributes.BoqLinesKey, out var lines))
            return null;

        if (!string.Equals(order.Status, FieldWorkStatus.InProgress, StringComparison.Ordinal))
            return $"BoQ lines are recorded only while the work is in progress; this order is '{order.Status}'.";

        return FieldWorkBoqLines.Validate(lines);
    }

    private static bool IsReplayOfLastAction(ServiceOrder order, FieldWorkTransitionRequest request) =>
        !string.IsNullOrEmpty(request.IdempotencyKey)
        && order.Attributes.TryGetValue(LastActionKeyAttribute, out var last)
        && string.Equals(last, request.IdempotencyKey, StringComparison.Ordinal);

    /// <summary>
    /// Merges the request's attributes (and its idempotency key) into <paramref name="order"/> and answers its device
    /// point, if any. The photo route's attributes are not taken from a request (<see cref="PhotoOwnedAttributes"/>).
    /// </summary>
    private static GeoPoint? MergeRequest(ServiceOrder order, FieldWorkTransitionRequest request)
    {
        if (request.Attributes is { Count: > 0 })
        {
            foreach (var (key, value) in request.Attributes.Where(a => !PhotoOwnedAttributes.Contains(a.Key)))
                order.Attributes[key] = value;
        }

        if (!string.IsNullOrEmpty(request.IdempotencyKey))
            order.Attributes[LastActionKeyAttribute] = request.IdempotencyKey;

        return request.DeviceLongitude is { } lon && request.DeviceLatitude is { } lat ? new GeoPoint(lon, lat) : null;
    }

    /// <summary>The action-log entry of the applied <paramref name="from"/> → new-status transition (XD01-640).</summary>
    private static OrderActionLog EntryOf(
        OrderType orderType, string from, ServiceOrder transitioned, string performedBy, TimeProvider timeProvider) =>
        new(FieldServiceCrossOrganizationAccess.PushedAction(orderType, from, transitioned.Status), performedBy,
            transitioned.UpdatedAt ?? timeProvider.GetUtcNow().UtcDateTime,
            Comment: $"{from} → {transitioned.Status}", ResultingStatus: transitioned.Status);
}
