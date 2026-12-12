using GeoAssets.FieldService.FieldWork;
using GeoAssets.Identity.Authentication;
using GeoAssets.Infrastructure.Observability;
using GeoAssets.NeutralOperator.Application.Bss;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Persistence;
using Microsoft.AspNetCore.Mvc;

namespace GeoAssets.FieldService.Server;

/// <summary>
/// Drives a FTTH drop-install order through <see cref="FtthDropInstallWorkflowGraph"/> (XD01-273,
/// never host-wired before XD01-280) via <see cref="FtthDropInstallActivationDispatchService"/>,
/// which also notifies the spawning BSS/OSS provider on activation (XD01-280's AC2). Same
/// "cross-tenant id looks like 404" convention as <c>FieldWorkInspectionRestApiExtensions</c>.
///
/// Also where two of XD01-287's ISP rollout KPIs are recorded: drop-install elapsed time
/// (<see cref="GeoAssetsMeter.RecordFtthDropInstallDuration"/>, once the transition reaches
/// <see cref="FtthDropInstallStatus.Activated"/>) and the optical-budget verification outcome
/// (<see cref="GeoAssetsMeter.RecordOpticalBudgetOutcome"/>, observed on the
/// TagAffixed→PtoPower edge) — this is the request boundary, not
/// <see cref="FtthDropInstallActivationDispatchService"/> itself, because
/// <c>core/GeoAssets.Workflow</c> deliberately carries no reference to
/// <c>GeoAssets.Infrastructure.Observability</c> (unlike its EFCore/messaging/host siblings) and
/// this ticket isn't introducing that as the first one.
///
/// Offline replay (XD01-653): the device's FTTH checklist queues its steps as actions (XD01-651) that sync replays here, so
/// the route takes the field-work route's contract — the request's attributes merged into the order before the guards
/// look (the OPM reading, and since XD01-653 every evidence photo slot on entering Activated, see
/// <see cref="FtthDropInstallTransitioner"/>), the caller's RowVersion (<c>409</c> when the order changed), an idempotency
/// key answered <c>Duplicate</c> when it repeats the last applied action, a same-status action that records attributes
/// only, and one action-log entry with the change in one transaction (<see cref="FieldWorkOrderWrites"/>). The activation
/// webhook is dispatched after that save. An order of another organization is reachable when the caller's mirrored grant
/// lets it take the edge's action (<see cref="FieldServiceCrossOrganizationAccess"/>, XD01-641); else 404.
/// </summary>
internal static class FtthDropInstallRestApiExtensions
{
    public static IEndpointRouteBuilder MapFtthDropInstallApi(
        this IEndpointRouteBuilder routes,
        string prefix = "/api/field-service/isp/ftth-drop-install")
    {
        routes.MapPost($"{prefix}/{{orderId}}/transition", TransitionAsync)
            .WithName("TransitionFtthDropInstallOrder")
            .WithSummary("Advances a FTTH drop-install order to a new status; notifies the spawning BSS/OSS provider when the order reaches Activated.")
            .Produces<FtthDropInstallTransitionResponse>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        return routes;
    }

    private static async Task<IResult> TransitionAsync(
        string orderId, FtthDropInstallTransitionRequest request, IServiceOrderRepository serviceOrders,
        OrderTypeRegistry orderTypeRegistry, FtthDropInstallActivationDispatchService dispatchService,
        [FromServices] FieldServiceCrossOrganizationAccess access, ICurrentUserAccessor currentUserAccessor,
        ServiceOrderDbContext db, TimeProvider timeProvider, GeoAssetsMeter metrics, CancellationToken ct)
    {
        var performedBy = (await currentUserAccessor.GetCurrentUserAsync(ct).ConfigureAwait(false))?.ExternalObjectId;
        if (string.IsNullOrEmpty(performedBy))
            return Results.Unauthorized();

        var ftthOrderType = orderTypeRegistry.Find(FtthDropInstallOrderTypes.FtthDropInstallId)
            ?? throw new InvalidOperationException($"OrderType '{FtthDropInstallOrderTypes.FtthDropInstallId}' is not registered.");

        var existing = await serviceOrders.GetByIdAsync(orderId, ct).ConfigureAwait(false);
        var action = existing is null ? OrderAction.Execute : FieldServiceCrossOrganizationAccess.PushedAction(ftthOrderType, existing.Status, request.NewStatus);
        if (existing is not ServiceOrder order || !await access.MayTakeActionAsync(order, action, ct).ConfigureAwait(false))
            return Results.NotFound();

        if (IsReplayOfLastAction(order, request))
        {
            return Results.Ok(FtthDropInstallTransitionResponse.FromResult(
                new FtthDropInstallTransitionResult(order, ActivationWebhookDispatched: false, ActivationWebhookFailureReason: null)) with { Duplicate = true });
        }

        var rowVersion = request.RowVersion ?? order.RowVersion;
        MergeRequest(order, request);
        var from = order.Status;
        var enteringPtoPower =
            string.Equals(from, FtthDropInstallStatus.TagAffixed, StringComparison.Ordinal) &&
            string.Equals(request.NewStatus, FtthDropInstallStatus.PtoPower, StringComparison.Ordinal);

        try
        {
            FtthDropInstallTransitioner.Transition(order, request.NewStatus, timeProvider, ftthOrderType);
            var entry = new OrderActionLog(action, performedBy, order.UpdatedAt ?? timeProvider.GetUtcNow().UtcDateTime,
                Comment: $"{from} → {order.Status}", ResultingStatus: order.Status);
            var saved = await FieldWorkOrderWrites.SaveWithActionAsync(serviceOrders, db, order, rowVersion, entry, ct).ConfigureAwait(false);

            if (enteringPtoPower)
                metrics.RecordOpticalBudgetOutcome("Passed");

            if (!IsEnteringActivated(from, request.NewStatus))
                return Results.Ok(FtthDropInstallTransitionResponse.FromResult(new FtthDropInstallTransitionResult(saved, false, null)));

            metrics.RecordFtthDropInstallDuration((timeProvider.GetUtcNow().UtcDateTime - saved.CreatedAt).TotalSeconds);
            var activation = await dispatchService.DispatchActivationAsync(saved, ct).ConfigureAwait(false);
            return Results.Ok(FtthDropInstallTransitionResponse.FromResult(activation));
        }
        catch (KeyNotFoundException)
        {
            return Results.NotFound();
        }
        catch (InvalidServiceOrderTransitionException ex)
        {
            if (enteringPtoPower)
                metrics.RecordOpticalBudgetOutcome("GuardBlocked");

            return Results.BadRequest(ex.Message);
        }
        catch (ServiceOrderConcurrencyException)
        {
            return Results.Conflict("This order was modified by another writer since it was last read. Reload and retry.");
        }
    }

    private static bool IsEnteringActivated(string from, string to) =>
        !string.Equals(from, FtthDropInstallStatus.Activated, StringComparison.Ordinal)
        && string.Equals(to, FtthDropInstallStatus.Activated, StringComparison.Ordinal);

    private static bool IsReplayOfLastAction(ServiceOrder order, FtthDropInstallTransitionRequest request) =>
        !string.IsNullOrEmpty(request.IdempotencyKey)
        && order.Attributes.TryGetValue(FieldWorkTransitionRestApiExtensions.LastActionKeyAttribute, out var last)
        && string.Equals(last, request.IdempotencyKey, StringComparison.Ordinal);

    private static void MergeRequest(ServiceOrder order, FtthDropInstallTransitionRequest request)
    {
        if (request.Attributes is { Count: > 0 })
        {
            foreach (var (key, value) in request.Attributes.Where(a => !PhotoOwnedAttributes.Contains(a.Key)))
                order.Attributes[key] = value;
        }

        if (!string.IsNullOrEmpty(request.IdempotencyKey))
            order.Attributes[FieldWorkTransitionRestApiExtensions.LastActionKeyAttribute] = request.IdempotencyKey;
    }
}
