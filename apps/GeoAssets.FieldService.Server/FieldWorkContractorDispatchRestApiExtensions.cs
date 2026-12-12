using GeoAssets.Core.Interfaces;
using GeoAssets.FieldService.Contractors;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Identity.Authentication;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Persistence;

namespace GeoAssets.FieldService.Server;

/// <summary>
/// XD01-641: the distributor dispatches one of its field-work orders to a contractor's technician —
/// <c>POST /api/field-service/orders/{id}/contractor-dispatch</c>. Access follows the grant model FieldService mirrors
/// from the kernel (<see cref="IMirroredCrossOrganizationEntitlements"/>): the contractor must hold a grant from the
/// order's organization for service orders of its type, issued by an administrator in Contractor access; without one
/// the dispatch is refused (<c>409 field-work.contractor-not-granted</c>), never granted here. A scoped grant reaches
/// only the orders carrying its scope, so the dispatch stamps the order with it (the <c>scopeId</c> attribute,
/// <see cref="IScopeableResource"/>): the contractor's technicians then pull, open and transition that order through
/// <see cref="FieldServiceCrossOrganizationAccess"/>, and none of the distributor's other orders. Grants of different
/// scopes are refused as ambiguous (<c>409 field-work.contractor-grant-ambiguous</c>).
///
/// The order also records the contractor (<see cref="ServiceOrderBoqAttributes.ContractorOrganizationIdKey"/>, which the
/// inspection's US ledger posts against) and the technician (<see cref="IServiceOrder.AssignedTo"/>), and moves to
/// <see cref="FieldWorkStatus.Dispatched"/> along the graph (from Scheduled; again from Dispatched to re-dispatch), with
/// one action-log entry, in one transaction. No <see cref="OrderDispatch"/> is recorded: it would make the contractor a
/// dispatch recipient, who keeps reading the order after its grant is revoked.
///
/// Only a caller of the order's own organization dispatches it; any other gets 404, as on every FieldService route.
/// </summary>
internal static class FieldWorkContractorDispatchRestApiExtensions
{
    public const string ContractorNotGrantedCode = "field-work.contractor-not-granted";
    public const string ContractorGrantAmbiguousCode = "field-work.contractor-grant-ambiguous";
    public const string ScopeIdAttribute = "scopeId";

    public static IEndpointRouteBuilder MapFieldWorkContractorDispatchApi(
        this IEndpointRouteBuilder routes,
        string prefix = "/api/field-service/orders")
    {
        routes.MapPost($"{prefix}/{{serviceOrderId}}/contractor-dispatch", HandleAsync)
        .RequireAuthorization(FieldServicePermissions.Assign)
        .WithName("DispatchFieldWorkToContractor")
        .WithSummary("Dispatches a field-work order to a contractor's technician under the contractor's grant from the order's organization.")
        .Produces<FieldWorkTransitionResponse>()
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        return routes;
    }

    private static async Task<IResult> HandleAsync(
        string serviceOrderId,
        FieldWorkContractorDispatchRequest request,
        IServiceOrderRepository serviceOrders,
        ITenantContext tenantContext,
        OrderTypeRegistry orderTypeRegistry,
        IMirroredCrossOrganizationEntitlements entitlements,
        ICurrentUserAccessor currentUserAccessor,
        ServiceOrderDbContext db,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        var dispatchedBy = (await currentUserAccessor.GetCurrentUserAsync(ct).ConfigureAwait(false))?.ExternalObjectId;
        if (string.IsNullOrEmpty(dispatchedBy))
            return Results.Unauthorized();

        var existing = await serviceOrders.GetByIdAsync(serviceOrderId, ct).ConfigureAwait(false);
        if (existing is not ServiceOrder order || order.OrganizationId != tenantContext.CurrentOrganizationId)
            return Results.NotFound();

        if (request.ContractorOrganizationId == Guid.Empty || request.ContractorOrganizationId == order.OrganizationId)
            return Results.BadRequest("A contractor organization other than the order's own is required.");
        if (string.IsNullOrWhiteSpace(request.TechnicianUserId))
            return Results.BadRequest("The technician's user id is required.");

        var orderType = orderTypeRegistry.Find(order.OrderTypeId);
        if (orderType is null)
            return Results.BadRequest($"OrderType '{order.OrderTypeId}' is not registered.");

        var mirrored = await entitlements.GetAsync(request.ContractorOrganizationId, string.Empty, ct).ConfigureAwait(false);
        var grant = ContractorDispatchGrant.For(mirrored.Grants, order);
        if (grant.Outcome != ContractorDispatchGrantOutcome.Granted)
            return GrantProblem(grant.Outcome);

        try
        {
            var saved = await DispatchAsync(order, orderType, request, grant.ScopeId, dispatchedBy, serviceOrders, db, timeProvider, ct)
                .ConfigureAwait(false);
            return Results.Ok(FieldWorkTransitionResponse.FromDomain(saved));
        }
        catch (InvalidServiceOrderTransitionException ex)
        {
            return Results.BadRequest($"An order in '{ex.From}' can't be dispatched: it must be Scheduled (or Dispatched, to re-dispatch).");
        }
        catch (ServiceOrderConcurrencyException)
        {
            return Results.Conflict("This order was modified by another writer since it was last read. Reload and retry.");
        }
        catch (KeyNotFoundException)
        {
            return Results.NotFound();
        }
    }

    private static Task<ServiceOrder> DispatchAsync(
        ServiceOrder order, OrderType orderType, FieldWorkContractorDispatchRequest request, string? scopeId,
        string dispatchedBy, IServiceOrderRepository serviceOrders, ServiceOrderDbContext db, TimeProvider timeProvider,
        CancellationToken ct)
    {
        var from = order.Status;
        if (scopeId is not null)
            order.Attributes[ScopeIdAttribute] = scopeId;
        order.Attributes[ServiceOrderBoqAttributes.ContractorOrganizationIdKey] = request.ContractorOrganizationId.ToString();
        order.AssignedTo = request.TechnicianUserId.Trim();
        FieldWorkOrderTransitioner.Apply(order, FieldWorkStatus.Dispatched, timeProvider, orderType);

        var entry = new OrderActionLog(
            OrderAction.Dispatch, dispatchedBy, order.UpdatedAt ?? timeProvider.GetUtcNow().UtcDateTime,
            Comment: $"{from} → {order.Status}: contractor {request.ContractorOrganizationId}, technician {order.AssignedTo}",
            ResultingStatus: order.Status);
        return FieldWorkOrderWrites.SaveWithActionAsync(serviceOrders, db, order, request.RowVersion, entry, ct);
    }

    private static IResult GrantProblem(ContractorDispatchGrantOutcome outcome)
    {
        var (code, title, detail) = outcome == ContractorDispatchGrantOutcome.Ambiguous
            ? (ContractorGrantAmbiguousCode, "The contractor holds grants of different scopes for these orders.",
               "Keep one scoped grant (or an organization-wide one) for this contractor in Contractor access.")
            : (ContractorNotGrantedCode, "The contractor holds no grant from this organization for these orders.",
               "Issue the contractor a grant for this order type in Contractor access, then dispatch again.");

        return Results.Problem(
            detail: detail,
            statusCode: StatusCodes.Status409Conflict,
            title: title,
            type: code,
            extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = code });
    }
}
