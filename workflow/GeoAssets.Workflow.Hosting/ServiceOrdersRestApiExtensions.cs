using System.Text.Json;
using Microsoft.Extensions.Options;
using GeoAssets.Core.Services;
using GeoAssets.Identity.Directory;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Persistence;
using GeoAssets.Workflow.Rules;
using GeoAssets.Workflow.Targets;

namespace GeoAssets.Workflow.Hosting;

/// <summary>
/// Maps Service Order + Order Type REST API endpoints onto any <see cref="IEndpointRouteBuilder"/>,
/// backed by whatever <see cref="IServiceOrderRepository"/>/<see cref="IOrderTypeRepository"/> is
/// registered in DI (see <c>AddWorkflowPersistence</c>).
///
/// Mounted at its own prefix (default <c>/api/workflow</c>), separate from
/// <c>GeoAssetsRestApiExtensions.MapGeoAssetsApi</c>'s <c>/api/geoassets</c> — Service Orders are a
/// distinct domain (Workflow module) from spatial features, and both are served from the same
/// origin, so a distinct path prefix costs nothing CORS-wise.
///
/// Domain exceptions from <c>ValidatingServiceOrderRepository</c>/<c>EFServiceOrderRepository</c>
/// are translated to HTTP status codes so <c>RestServiceOrderRepository</c> (the client) can
/// re-throw the same exception types regardless of backend, honoring
/// <see cref="IServiceOrderWriter"/>'s documented contract.
///
/// Every write endpoint on an existing order is gated by <see cref="ServiceOrderRules"/>
/// (XD01-16) — the same deny-overrides engine the Blazor client already evaluates — via
/// <c>OrderAction</c>: dispatch → <c>Dispatch</c>; the action log endpoint → the action
/// the caller is actually logging; create → <c>CanCreate</c>. <c>PUT</c> (a whole-order
/// replace with no single corresponding <c>OrderAction</c>) and <c>DELETE</c> (a hard
/// delete, likewise unnamed in the enum) reuse <c>Annotate</c> and <c>Cancel</c> respectively
/// as the closest existing verb — see the deny-reason "reason" field returned on 403 for
/// exactly which rule declined. Order Type CRUD is unchanged/ungated: that's configuration
/// data, not a per-order action <c>ServiceOrderRules</c> governs.
///
/// <b>Organization gate (XD01-332).</b> <see cref="ServiceOrderRules"/> refuses a caller
/// outside the order's organization before any rule runs; every route here answers that
/// refusal with the same 404 as an unknown order id (see <see cref="ServiceOrderRouteAccess"/>),
/// and keeps 403 for a caller inside the gate whom the rules decline. The read routes, which
/// evaluate no rule, apply the gate themselves: by id and parent through
/// <see cref="ServiceOrderRouteAccess.FindReadableAsync"/>, lists through
/// <see cref="ServiceOrderRouteAccess.KeepReadableAsync"/>. Create stamps the caller's own
/// organization; update never changes it (<see cref="ServiceOrderOrganization"/>).
///
/// Reads additionally call <c>.RequireAuthorization("serviceorders:read")</c> (XD01-127) —
/// a raw <c>AppPermission.Code</c> already seeded and granted to every built-in role
/// (<c>GeoIdentitySeeder</c>), resolved the same way as the Identity endpoints' per-route
/// codes (XD01-15). Writes are deliberately left as-is rather than also gated by a raw
/// permission code: <c>ServiceOrderRules</c> already evaluates the caller's permissions
/// per-order (Creator/Assignee/Role rules, XD01-16), which a blanket
/// <c>"serviceorders:edit"</c> check would not improve — and no such code exists in
/// <c>GeoIdentitySeeder</c>, which seeds <c>create</c>/<c>read</c>/<c>assign</c>/
/// <c>complete</c>/<c>cancel</c> instead.
/// </summary>
public static partial class ServiceOrdersRestApiExtensions
{
    private static readonly string[] EmptySchemaBodyError = ["Request body must contain a JSON Schema document."];

    private static readonly string[] UndefinedRecipientActionError = ["recipientActions may only name order actions."];

    private const string ReadPolicy = "serviceorders:read";

    public static IEndpointRouteBuilder MapServiceOrdersApi(
        this IEndpointRouteBuilder routes,
        string prefix = "/api/workflow")
    {
        var opts = GeoJsonSerializer.Options;

        MapServiceOrderReads(routes, prefix, opts);
        MapServiceOrderWrites(routes, prefix, opts);
        MapOrderTypesApi(routes, prefix, opts);

        return routes;
    }

    // ── Service Orders — reads ──────────────────────────────────────────────

    private static void MapServiceOrderReads(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        MapServiceOrderLists(routes, prefix, opts);
        MapServiceOrderFilteredLists(routes, prefix, opts);
        MapServiceOrderById(routes, prefix, opts);
    }

    /// <summary>
    /// Every list is what the store returns for the caller's tenant, narrowed again to the
    /// orders the caller passes the organization gate on (XD01-332, see
    /// <see cref="ServiceOrderRouteAccess.KeepReadableAsync"/>).
    /// </summary>
    private static async Task<IResult> ListAsync(
        Task<IReadOnlyList<IServiceOrder>> query, ServiceOrderRules rules,
        ServerWorkflowPrincipalFactory principalFactory, IServiceProvider services, JsonSerializerOptions opts, CancellationToken ct)
    {
        var orders = await query.ConfigureAwait(false);
        var readable = await ServiceOrderRouteAccess.KeepReadableAsync(orders, rules, principalFactory, ct).ConfigureAwait(false);
        await ServiceOrderDisplayNames.HydrateAsync(readable, DisplayNameDirectory(services), ct).ConfigureAwait(false);
        return Results.Json(readable, opts);
    }

    /// <summary>
    /// The host's <see cref="IIdentityDisplayNameDirectory"/> the read routes resolve their orders' display names through
    /// (XD01-682); <see cref="NoIdentityDisplayNameDirectory"/> on a host that registers none.
    /// </summary>
    private static IIdentityDisplayNameDirectory DisplayNameDirectory(IServiceProvider services) =>
        services.GetService<IIdentityDisplayNameDirectory>() ?? new NoIdentityDisplayNameDirectory();

    /// <summary>The orders of <paramref name="query"/> in <paramref name="status"/>; all of them when no status is given.</summary>
    private static async Task<IReadOnlyList<IServiceOrder>> InStatusAsync(Task<IReadOnlyList<IServiceOrder>> query, string? status)
    {
        var orders = await query.ConfigureAwait(false);
        return string.IsNullOrEmpty(status)
            ? orders
            : [.. orders.Where(o => string.Equals(o.Status, status, StringComparison.Ordinal))];
    }

    /// <summary>
    /// The caller's orders plus, on a host that registers an <see cref="ICrossOrganizationServiceOrderReader"/> (the kernel),
    /// the orders its organization's grants reach (XD01-408, see <see cref="GrantedServiceOrderList"/>), each kept by the
    /// organization gate as the by-id read keeps it. A host without a reader answers exactly as every other list does.
    /// </summary>
    private static async Task<IResult> ListAllAsync(
        IServiceOrderRepository repo, ServiceOrderRules rules, ServerWorkflowPrincipalFactory principalFactory,
        IServiceProvider services, JsonSerializerOptions opts, CancellationToken ct)
    {
        var crossOrganization = services.GetService<ICrossOrganizationServiceOrderReader>();
        if (crossOrganization is null)
            return await ListAsync(repo.GetAllAsync(ct), rules, principalFactory, services, opts, ct).ConfigureAwait(false);

        var own = await repo.GetAllAsync(ct).ConfigureAwait(false);
        var principal = await principalFactory.CreateAsync(ct).ConfigureAwait(false);
        var orders = await GrantedServiceOrderList.ComposeAsync(own, crossOrganization, rules, principal, ct).ConfigureAwait(false);
        await ServiceOrderDisplayNames.HydrateAsync(orders, DisplayNameDirectory(services), ct).ConfigureAwait(false);
        return Results.Json(orders, opts);
    }

    private static void MapServiceOrderLists(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        routes.MapGet($"{prefix}/service-orders", (
            IServiceOrderRepository repo, ServiceOrderRules rules, ServerWorkflowPrincipalFactory principalFactory,
            IServiceProvider services, CancellationToken ct) =>
            ListAllAsync(repo, rules, principalFactory, services, opts, ct)).RequireAuthorization(ReadPolicy);

        routes.MapGet($"{prefix}/service-orders/roots", (
            IServiceOrderRepository repo, ServiceOrderRules rules, ServerWorkflowPrincipalFactory principalFactory, IServiceProvider services, CancellationToken ct) =>
            ListAsync(repo.GetRootsAsync(ct), rules, principalFactory, services, opts, ct)).RequireAuthorization(ReadPolicy);

        routes.MapGet($"{prefix}/service-orders/{{id}}/children", (
            string id, IServiceOrderRepository repo, ServiceOrderRules rules, ServerWorkflowPrincipalFactory principalFactory, IServiceProvider services, CancellationToken ct) =>
            ListAsync(repo.GetChildrenAsync(id, ct), rules, principalFactory, services, opts, ct)).RequireAuthorization(ReadPolicy);
    }

    private static void MapServiceOrderFilteredLists(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        routes.MapGet($"{prefix}/service-orders/by-status/{{status}}", (
            string status, IServiceOrderRepository repo, ServiceOrderRules rules, ServerWorkflowPrincipalFactory principalFactory, IServiceProvider services, CancellationToken ct) =>
            ListAsync(repo.GetByStatusAsync(status, ct), rules, principalFactory, services, opts, ct)).RequireAuthorization(ReadPolicy);

        routes.MapGet($"{prefix}/service-orders/by-assignee/{{userId}}", (
            string userId, IServiceOrderRepository repo, ServiceOrderRules rules, ServerWorkflowPrincipalFactory principalFactory, IServiceProvider services, CancellationToken ct) =>
            ListAsync(repo.GetByAssigneeAsync(userId, ct), rules, principalFactory, services, opts, ct)).RequireAuthorization(ReadPolicy);

        routes.MapGet($"{prefix}/service-orders/by-creator/{{userId}}", (
            string userId, IServiceOrderRepository repo, ServiceOrderRules rules, ServerWorkflowPrincipalFactory principalFactory, IServiceProvider services, CancellationToken ct) =>
            ListAsync(repo.GetByCreatorAsync(userId, ct), rules, principalFactory, services, opts, ct)).RequireAuthorization(ReadPolicy);

        // XD01-365: an optional ?status= narrows the type's orders to one state (e.g. the tenant portal's flagged notices).
        routes.MapGet($"{prefix}/service-orders/by-order-type/{{orderTypeId}}", (
            string orderTypeId, string? status, IServiceOrderRepository repo, ServiceOrderRules rules,
            ServerWorkflowPrincipalFactory principalFactory, IServiceProvider services, CancellationToken ct) =>
            ListAsync(InStatusAsync(repo.GetByOrderTypeAsync(orderTypeId, ct), status), rules, principalFactory, services, opts, ct))
            .RequireAuthorization(ReadPolicy);

        routes.MapGet($"{prefix}/service-orders/by-date-range", (
            DateTime from, DateTime to, IServiceOrderRepository repo, ServiceOrderRules rules,
            ServerWorkflowPrincipalFactory principalFactory, IServiceProvider services, CancellationToken ct) =>
            ListAsync(repo.GetByDateRangeAsync(from, to, ct), rules, principalFactory, services, opts, ct)).RequireAuthorization(ReadPolicy);

        routes.MapGet($"{prefix}/service-orders/dispatched-to/{{targetId}}", (
            string targetId, DispatchTargetType targetType, IServiceOrderRepository repo, ServiceOrderRules rules,
            ServerWorkflowPrincipalFactory principalFactory, IServiceProvider services, CancellationToken ct) =>
            ListAsync(repo.GetDispatchedToAsync(targetId, targetType, ct), rules, principalFactory, services, opts, ct)).RequireAuthorization(ReadPolicy);
    }

    /// <summary>
    /// The two reads that fetch one order past the tenant filter. Both answer 404 for an order
    /// the caller is outside the organization of, exactly as for one that does not exist.
    /// </summary>
    private static void MapServiceOrderById(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        routes.MapGet($"{prefix}/service-orders/{{id}}", async (
            string id, IServiceOrderRepository repo, ServiceOrderRules rules,
            ServerWorkflowPrincipalFactory principalFactory, IServiceProvider services, CancellationToken ct) =>
        {
            var order = await ServiceOrderRouteAccess.FindReadableAsync(id, repo, rules, principalFactory, ct).ConfigureAwait(false);
            if (order is null) return Results.NotFound();

            await ServiceOrderDisplayNames.HydrateAsync([order], DisplayNameDirectory(services), ct).ConfigureAwait(false);
            return Results.Json(order, opts);
        }).RequireAuthorization(ReadPolicy);

        routes.MapGet($"{prefix}/service-orders/{{id}}/parent", async (
            string id, IServiceOrderRepository repo, ServiceOrderRules rules,
            ServerWorkflowPrincipalFactory principalFactory, IServiceProvider services, CancellationToken ct) =>
        {
            var parent = await ServiceOrderRouteAccess
                .KeepIfReadableAsync(await repo.GetParentAsync(id, ct).ConfigureAwait(false), rules, principalFactory, ct)
                .ConfigureAwait(false);
            if (parent is null) return Results.NotFound();

            await ServiceOrderDisplayNames.HydrateAsync([parent], DisplayNameDirectory(services), ct).ConfigureAwait(false);
            return Results.Json(parent, opts);
        }).RequireAuthorization(ReadPolicy);
    }

    // ── Service Orders — writes ─────────────────────────────────────────────

    private static void MapServiceOrderWrites(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        MapServiceOrderCreateAndUpdate(routes, prefix, opts);
        MapServiceOrderActionsAndDelete(routes, prefix, opts);
    }

    private static void MapServiceOrderCreateAndUpdate(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        MapServiceOrderCreate(routes, prefix, opts);
        MapServiceOrderUpdate(routes, prefix, opts);
    }

    private static void MapServiceOrderCreate(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        routes.MapPost($"{prefix}/service-orders", async (
            HttpRequest req, IServiceOrderRepository repo, OrderTypeRegistry orderTypeRegistry,
            ServiceOrderRules rules, ServerWorkflowPrincipalFactory principalFactory,
            IOptions<ServiceOrderSourceOptions> sources) =>
        {
            var order = await JsonSerializer.DeserializeAsync<ServiceOrder>(req.Body, opts).ConfigureAwait(false);
            if (order is null) return Results.BadRequest("Invalid service order.");

            // Looks up OrderTypeRegistry (the seeded-defaults + DB-persisted-overlay singleton,
            // AddOrderTypeRegistry()/LoadRegistryFromDbAsync in Program.cs) rather than
            // IOrderTypeRepository (raw DB rows only) — the 3 built-in order types are seeded in
            // code, never written to the database, so checking the repository directly rejected
            // every built-in type as "unknown" even though OrderTypes.All (the client's own view
            // of the same registry) correctly listed them as creatable.
            var orderType = orderTypeRegistry.Find(order.OrderTypeId);
            if (orderType is null) return Results.BadRequest($"Unknown order type '{order.OrderTypeId}'.");

            var principal = await principalFactory.CreateAsync().ConfigureAwait(false);
            if (!rules.CanCreate(principal, orderType))
                return Results.Json(new { reason = "Not authorized to create orders of this type." },
                    statusCode: StatusCodes.Status403Forbidden);

            try
            {
                // XD01-332: an order is created under its creator's own organization — stamped
                // with it when the body states none, refused when the body states another.
                var owned = ServiceOrderOrganization.ForCreation(order, ServiceOrderRouteAccess.OrganizationOf(principal));
                // ADR-003 D1 (XD01-519): an order on a silo's features only on a host that takes orders on that silo,
                // and only for the organization that owns it.
                var sourced = ServiceOrderSource.ForCreation(owned, sources.Value.SiloSources);
                await repo.AddAsync(sourced).ConfigureAwait(false);
                return Results.Created(new Uri($"{prefix}/service-orders/{order.Id}", UriKind.Relative), null);
            }
            catch (ServiceOrderOrganizationException ex)
            {
                return Results.Json(new { reason = ex.Message }, statusCode: StatusCodes.Status403Forbidden);
            }
            catch (ServiceOrderSourceException ex)
            {
                return SourceProblem(ex);
            }
            catch (ServiceOrderAttributeValidationException ex)
            {
                return Results.BadRequest(new { orderTypeId = ex.OrderTypeId, errors = ex.Errors });
            }
        });
    }

    /// <summary>
    /// The refusal of an order's source (XD01-519): 400 <see cref="ServiceOrderSource.InvalidCode"/>, 422
    /// <see cref="ServiceOrderSource.UnsupportedCode"/> or 403 <see cref="ServiceOrderSource.NotOwnedCode"/>, naming the
    /// source under <c>sourceTenantDomain</c>.
    /// </summary>
    private static IResult SourceProblem(ServiceOrderSourceException ex)
    {
        var (status, title) = ex.Code switch
        {
            ServiceOrderSource.InvalidCode => (StatusCodes.Status400BadRequest, "The service order's source is invalid."),
            ServiceOrderSource.NotOwnedCode => (StatusCodes.Status403Forbidden, "The service order's organization does not own its source."),
            _ => (StatusCodes.Status422UnprocessableEntity, "This host takes no service orders on that source."),
        };

        return WorkflowProblemResults.Create(status, ex.Code, title, ex.Message, ("sourceTenantDomain", ex.SourceTenantDomain));
    }

    private static void MapServiceOrderUpdate(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        routes.MapPut($"{prefix}/service-orders/{{id}}", async (
            string id, HttpRequest req, IServiceOrderRepository repo,
            ServiceOrderRules rules, ServerWorkflowPrincipalFactory principalFactory) =>
        {
            var order = await JsonSerializer.DeserializeAsync<ServiceOrder>(req.Body, opts).ConfigureAwait(false);
            if (order is null) return Results.BadRequest("Invalid service order.");
            if (!string.Equals(order.Id, id, StringComparison.Ordinal)) return Results.BadRequest("Route id does not match body id.");

            var existing = await repo.GetByIdAsync(id).ConfigureAwait(false);
            if (existing is null) return Results.NotFound();

            var principal = await principalFactory.CreateAsync().ConfigureAwait(false);
            // XD01-333: a recipient of the order's dispatch replaces it only when the order's type
            // lets it edit the order, and even then never changes what the order is.
            var verdict = rules.EvaluateReplace(principal, existing, order);
            if (!verdict.Allowed) return ServiceOrderRouteAccess.Refusal(verdict);

            try
            {
                // XD01-332: the organization is fixed at creation. A body that states another
                // one is refused here, whatever repository is registered behind the route.
                await repo.UpdateAsync(ServiceOrderOrganization.ForUpdate(existing, order)).ConfigureAwait(false);
                return Results.NoContent();
            }
            catch (ServiceOrderOrganizationException ex)
            {
                return Results.BadRequest(new { code = ServiceOrderOrganization.ChangeRefusedCode, reason = ex.Message });
            }
            catch (ServiceOrderAttributeValidationException ex)
            {
                return Results.BadRequest(new { orderTypeId = ex.OrderTypeId, errors = ex.Errors });
            }
            catch (InvalidServiceOrderTransitionException ex)
            {
                return Results.BadRequest(new { from = ex.From, to = ex.To });
            }
            catch (TransitionGuardDeniedException ex)
            {
                return TransitionGuardProblem(ex);
            }
            catch (ServiceOrderConcurrencyException)
            {
                return Results.Conflict();
            }
            catch (TargetLedgerUnavailableException ex)
            {
                // A host whose targets live in the global ledger (XD01-382) releases them in the closing transition;
                // the ledger being down rolls the transition back and is a retryable 503, not a 500.
                return WorkflowProblemResults.FromException(ex, id)!;
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
        });
    }

    private static void MapServiceOrderActionsAndDelete(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        MapServiceOrderDispatchAndActions(routes, prefix, opts);
        MapServiceOrderDelete(routes, prefix);
    }

    private static void MapServiceOrderDispatchAndActions(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        routes.MapPost($"{prefix}/service-orders/{{id}}/dispatch", async (
            string id, HttpRequest req, IServiceOrderRepository repo,
            ServiceOrderRules rules, ServerWorkflowPrincipalFactory principalFactory) =>
        {
            var dispatch = await JsonSerializer.DeserializeAsync<OrderDispatch>(req.Body, opts).ConfigureAwait(false);
            if (dispatch is null) return Results.BadRequest("Invalid dispatch.");

            var order = await repo.GetByIdAsync(id).ConfigureAwait(false);
            if (order is null) return Results.NotFound();

            var principal = await principalFactory.CreateAsync().ConfigureAwait(false);
            var verdict = rules.Evaluate(principal, OrderAction.Dispatch, order);
            if (!verdict.Allowed) return ServiceOrderRouteAccess.Refusal(verdict);

            try
            {
                await repo.AppendDispatchAsync(id, dispatch).ConfigureAwait(false);
                return Results.NoContent();
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
        });

        MapServiceOrderActions(routes, prefix, opts);
    }

    private static void MapServiceOrderActions(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        routes.MapPost($"{prefix}/service-orders/{{id}}/actions", async (
            string id, HttpRequest req, IServiceOrderRepository repo, OrderTypeRegistry orderTypes,
            ServiceOrderRules rules, ServerWorkflowPrincipalFactory principalFactory,
            IEnumerable<IOrderActionHandler> handlers, CancellationToken ct) =>
        {
            var entry = await JsonSerializer.DeserializeAsync<OrderActionLog>(req.Body, opts, ct).ConfigureAwait(false);
            if (entry is null) return Results.BadRequest("Invalid action.");

            var order = await repo.GetByIdAsync(id, ct).ConfigureAwait(false);
            if (order is null) return Results.NotFound();

            var principal = await principalFactory.CreateAsync(ct).ConfigureAwait(false);
            // XD01-336: a recipient takes the actions its order's type lets it take, each only along its own transition.
            var verdict = rules.EvaluateAppend(principal, order, entry);
            if (!verdict.Allowed) return ServiceOrderRouteAccess.Refusal(verdict);

            // XD01-360: an action a module's handler claims is that handler's write (e.g. an approval that commits the
            // occupancy staged on the order's poles, XD01-318); every other action is the default append below.
            var orderType = orderTypes.Find(order.OrderTypeId);
            if (orderType is not null && new OrderActionHandlerRegistry(handlers).Find(orderType, entry) is { } handler)
            {
                var outcome = await handler.HandleAsync(new OrderActionContext(order, orderType, entry, principal), ct).ConfigureAwait(false);
                return OrderActionResults.ToResult(outcome);
            }

            try
            {
                await repo.AppendActionAsync(id, entry, ct).ConfigureAwait(false);
                return Results.NoContent();
            }
            catch (InvalidServiceOrderTransitionException ex)
            {
                return Results.BadRequest(new { from = ex.From, to = ex.To });
            }
            catch (TransitionGuardDeniedException ex)
            {
                return TransitionGuardProblem(ex);
            }
            catch (TargetLedgerUnavailableException ex)
            {
                return WorkflowProblemResults.FromException(ex, id)!;
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
        });
    }

    /// <summary>
    /// A transition an <see cref="ITransitionGuard"/> denied (XD01-362): 409 with the guard's own code, its reason and the
    /// transition, so a client tells it apart from an illegal edge (400) or a changed order (409 without a body).
    /// </summary>
    private static IResult TransitionGuardProblem(TransitionGuardDeniedException denied) =>
        WorkflowProblemResults.Create(
            StatusCodes.Status409Conflict, denied.Verdict.Code ?? "workflow.transition-denied",
            "The transition was denied.", denied.Verdict.Reason, ("from", denied.From), ("to", denied.To));

    private static void MapServiceOrderDelete(IEndpointRouteBuilder routes, string prefix)
    {
        routes.MapDelete($"{prefix}/service-orders/{{id}}", async (
            string id, IServiceOrderRepository repo,
            ServiceOrderRules rules, ServerWorkflowPrincipalFactory principalFactory) =>
        {
            var order = await repo.GetByIdAsync(id).ConfigureAwait(false);
            if (order is null) return Results.NotFound();

            var principal = await principalFactory.CreateAsync().ConfigureAwait(false);
            var verdict = rules.Evaluate(principal, OrderAction.Cancel, order);
            if (!verdict.Allowed) return ServiceOrderRouteAccess.Refusal(verdict);

            await repo.DeleteAsync(id).ConfigureAwait(false);
            return Results.NoContent();
        });
    }
}
