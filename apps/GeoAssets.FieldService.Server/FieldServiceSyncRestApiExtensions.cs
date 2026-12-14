using System.Text.Json;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Core.Services;
using GeoAssets.Identity.Directory;
using GeoAssets.NeutralOperator.Application;
using GeoAssets.Workflow.Hosting;
using GeoAssets.Workflow.Orders;
using Microsoft.AspNetCore.Mvc;

namespace GeoAssets.FieldService.Server;

/// <summary>
/// Maps the mobile offline-sync endpoints (XD01-208) onto any <see cref="IEndpointRouteBuilder"/>
/// — the entry point .NET MAUI field clients hit to pull/push <see cref="IServiceOrder"/> deltas,
/// ahead of the deterministic 3-way conflict reconciliation engine tracked separately (that work
/// replaces the simple "last write wins, surface a conflict" behavior here, not add to it).
///
/// Deliberately scoped to orders that already exist server-side: a field crew's mobile client
/// receives its dispatched orders via <see cref="MapPull"/>, works on them offline, then pushes
/// results back via <see cref="MapPush"/> — it never originates a brand-new order type from the
/// field, so this surface doesn't need the order-type-registry/creation-rules machinery
/// <c>ServiceOrdersRestApiExtensions.MapServiceOrderCreate</c> (GeoAssets.Server) depends on,
/// which this host doesn't register. Pushing an id with no matching existing order is reported
/// as a per-item failure, not silently created.
///
/// Tenant boundary: <see cref="MapPull"/> returns the caller's own organization's orders through
/// <see cref="ServiceOrderDbContext"/>'s global query filter (same as every other read through
/// <see cref="IServiceOrderRepository.GetAllAsync"/>), plus — since XD01-328 — the orders of other organizations the
/// caller may view under the cross-organization rule (XD01-326), fetched through an explicit grant-aware path
/// (<see cref="FieldServiceCrossOrganizationAccess"/>): the tenant filter and row-level security stay on for everything
/// else. Each order carries its <see cref="IOrgOwnedResource.OrganizationId"/>, so the app tells the two apart.
/// <see cref="MapPush"/> cannot rely on the filter — <c>EFServiceOrderRepository.GetByIdAsync</c> deliberately calls
/// <c>IgnoreQueryFilters()</c> — so it accepts a push for an order of the caller's own tenant, as before, or for another
/// organization's order the rule allows the pushed action on (<see cref="FieldServiceCrossOrganizationAccess.MayPushAsync"/>);
/// anything else is reported identically to "order not found" rather than a distinguishable 403 (same reasoning as
/// <c>ContractorUsLedgerRestApiExtensions</c>, XD01-207). A push never moves an order to another organization, and the one
/// order this surface creates (a pole census) is created under the caller's own tenant only — see
/// <see cref="ServiceOrderOrganization"/>.
/// </summary>
internal static class FieldServiceSyncRestApiExtensions
{
    /// <summary>
    /// <see cref="ServiceOrder.Attributes"/> key the last successfully-applied push's
    /// idempotency key is stamped under (XD01-236) — the dedup check's source of truth.
    /// </summary>
    internal const string LastPushIdempotencyKeyAttribute = "lastPushIdempotencyKey";

    public static IEndpointRouteBuilder MapFieldServiceSyncApi(
        this IEndpointRouteBuilder routes,
        string prefix = "/api/field-service/sync")
    {
        var opts = GeoJsonSerializer.Options;

        MapPull(routes, prefix, opts);
        MapPush(routes, prefix, opts);

        return routes;
    }

    private static void MapPull(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        routes.MapGet($"{prefix}/service-orders", async (
            DateTime sinceUtc, IServiceOrderRepository repo,
            [FromServices] FieldServiceCrossOrganizationAccess crossOrganizationAccess,
            IServiceProvider services, CancellationToken ct) =>
        {
            // GetAllAsync(), not a dedicated indexed query — this is the deliberately simple
            // first-cut sync surface the class doc comment describes; a change-feed query
            // (likely alongside the XD01-223 reconciliation engine, once there's a real access
            // pattern to optimize for) can replace the in-memory filter below without changing
            // this route's contract.
            var orders = await repo.GetAllAsync(ct).ConfigureAwait(false);
            var granted = await crossOrganizationAccess.GetViewableOrdersOfOtherOrganizationsAsync(ct).ConfigureAwait(false);
            var modified = orders.Concat(granted).Where(o => o.CreatedAt >= sinceUtc || o.UpdatedAt >= sinceUtc).ToList();
            // XD01-682: the offline app shows who created, holds and worked each order by name, resolved here once.
            var displayNames = services.GetService<IIdentityDisplayNameDirectory>() ?? new NoIdentityDisplayNameDirectory();
            await ServiceOrderDisplayNames.HydrateAsync(modified, displayNames, ct).ConfigureAwait(false);

            return Results.Json(modified, opts);
        })
        .WithName("PullServiceOrderDeltas")
        .WithSummary("Pulls ServiceOrders created or updated since sinceUtc: the caller's own tenant's, and other organizations' the caller may view under a cross-organization grant.");
    }

    private static void MapPush(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        routes.MapPost($"{prefix}/service-orders", async (
            HttpRequest req, IServiceOrderRepository repo, ITenantContext tenantContext,
            [FromServices] FieldServiceCrossOrganizationAccess crossOrganizationAccess,
            IGeoCoreClient geoCoreClient, [FromServices] IOrganizationScopedGeoCoreClient scopedGeoCoreClient,
            TimeProvider timeProvider, CancellationToken ct) =>
        {
            var incoming = await JsonSerializer.DeserializeAsync<List<PushServiceOrderItem>>(req.Body, opts, ct).ConfigureAwait(false);
            if (incoming is null) return Results.BadRequest("Invalid service order batch.");

            // Sequential, not parallel: multiple items in one batch can legitimately target the
            // same ServiceOrder.Id (a device that queued several edits offline before
            // reconnecting) — each item's own fresh GetByIdAsync must see the previous item's
            // write, not race it.
            var results = new List<PushServiceOrderResult>(incoming.Count);
            foreach (var item in incoming)
            {
                results.Add(await PushOneAsync(
                    item, repo, tenantContext, crossOrganizationAccess, geoCoreClient, scopedGeoCoreClient, timeProvider, ct).ConfigureAwait(false));
            }

            return Results.Ok(results);
        })
        .WithName("PushServiceOrderDeltas")
        .WithSummary("Pushes locally-modified ServiceOrders for orders that already exist under the caller's own tenant, or under another organization whose grant allows the pushed action, deduped by idempotency key.")
        .Produces<List<PushServiceOrderResult>>()
        .Produces(StatusCodes.Status400BadRequest);
    }

    private static async Task<PushServiceOrderResult> PushOneAsync(
        PushServiceOrderItem item, IServiceOrderRepository repo, ITenantContext tenantContext,
        FieldServiceCrossOrganizationAccess crossOrganizationAccess,
        IGeoCoreClient geoCoreClient, IOrganizationScopedGeoCoreClient scopedGeoCoreClient,
        TimeProvider timeProvider, CancellationToken ct)
    {
        var order = item.Order;
        var existing = await repo.GetByIdAsync(order.Id, ct).ConfigureAwait(false);

        // XD01-260: a pole census inspection is the one order type this field client originates
        // itself rather than receiving pre-dispatched (MapPull's doc comment's "never originates
        // a brand-new order type from the field" rule still holds for every other order type —
        // this is a narrow, explicitly-scoped exception for this one, not a general
        // field-origination mechanism). First push creates it, then stages its geo_entity
        // slot-occupancy mutation directly — the ACID transactional-outbox route
        // (InspectionCommitService) is reserved for billable contractor BoQ postings, which a
        // census submission has none of, so this applies the mutation inline, best-effort, on
        // the sync path itself rather than reusing that unrelated pipeline.
        if (existing is null && string.Equals(order.OrderTypeId, PoleCensusOrderTypes.PoleCensusInspectionId, StringComparison.Ordinal))
            return await PushNewPoleCensusAsync(item, repo, tenantContext, geoCoreClient, scopedGeoCoreClient, timeProvider, ct).ConfigureAwait(false);

        if (existing is null)
            return new PushServiceOrderResult(order.Id, Success: false, Error: "ServiceOrder not found.");

        // XD01-328: the caller's own tenant's order, or another organization's whose grant allows the pushed action.
        if (!await crossOrganizationAccess.MayPushAsync(existing, order, ct).ConfigureAwait(false))
            return new PushServiceOrderResult(order.Id, Success: false, Error: "ServiceOrder not found.");

        // A reconnect burst may replay the same already-applied item (the client never saw the
        // first attempt's ack) — short-circuit rather than re-run UpdateAsync, which would
        // otherwise either silently double-apply or spuriously conflict against the RowVersion
        // the first successful attempt already advanced.
        if (existing.Attributes.TryGetValue(LastPushIdempotencyKeyAttribute, out var lastKey) &&
            string.Equals(lastKey, item.IdempotencyKey, StringComparison.Ordinal))
        {
            return new PushServiceOrderResult(order.Id, Success: true, Error: null, Duplicate: true);
        }

        order.Attributes[LastPushIdempotencyKeyAttribute] = item.IdempotencyKey;

        try
        {
            await repo.UpdateAsync(order, ct).ConfigureAwait(false);
            return new PushServiceOrderResult(order.Id, Success: true, Error: null);
        }
        catch (ServiceOrderConcurrencyException)
        {
            return new PushServiceOrderResult(order.Id, Success: false,
                Error: "Conflict: this order was modified by another writer since the client's last pull.");
        }
        catch (InvalidServiceOrderTransitionException ex)
        {
            return new PushServiceOrderResult(order.Id, Success: false, Error: ex.Message);
        }
        catch (ServiceOrderOrganizationException ex)
        {
            // XD01-332: the pushed copy states another organization than the stored order's.
            return new PushServiceOrderResult(order.Id, Success: false, Error: ex.Message);
        }
    }

    /// <summary>
    /// First sync of a mobile-originated pole census (XD01-260): persists the order, then builds
    /// and applies its slot-occupancy mutation directly via <see cref="IGeoCoreClient"/> — the
    /// AC's "synced submission updates the pole's slot occupancy in geo_entity". The order is
    /// still created even if the mutation fails (the census record itself is the primary
    /// artifact; the geo_entity projection is reported as a per-item error so the client can
    /// retry just the projection without re-submitting the whole form). The batch is addressed to the pole's owner
    /// (XD01-670): the pole is read as the census organization sees it (<see cref="IOrganizationScopedGeoCoreClient"/>)
    /// and its own organization — none for a shared pole — is the one the kernel applies the batch under, so a census
    /// writes only a pole its organization can see; a pole it can't, or a kernel that refuses or can't be reached, is
    /// that per-item error, never a failed push. The census is stored with
    /// the push's idempotency key (XD01-637), so a replay of this first push is answered as a
    /// duplicate instead of being applied again as an update.
    /// </summary>
    private static async Task<PushServiceOrderResult> PushNewPoleCensusAsync(
        PushServiceOrderItem item, IServiceOrderRepository repo, ITenantContext tenantContext,
        IGeoCoreClient geoCoreClient, IOrganizationScopedGeoCoreClient scopedGeoCoreClient,
        TimeProvider timeProvider, CancellationToken ct)
    {
        var pushed = item.Order;
        // XD01-332: a census is recorded under the caller's own tenant and no other — stamped
        // with it when the pushed order states no organization, refused when it states another
        // (and nothing is stored, nor any mutation sent to Core, under that other organization).
        ServiceOrder order;
        try
        {
            order = ServiceOrderOrganization.ForCreation(pushed, tenantContext.CurrentOrganizationId);
            // ADR-003 D1 (XD01-519): a census is of the kernel's poles; this host takes no orders on a silo's features.
            order = ServiceOrderSource.ForCreation(order, []);
        }
        catch (ServiceOrderOrganizationException ex)
        {
            return new PushServiceOrderResult(pushed.Id, Success: false, Error: ex.Message);
        }
        catch (ServiceOrderSourceException ex)
        {
            return new PushServiceOrderResult(pushed.Id, Success: false, Error: ex.Message);
        }

        order.Attributes[LastPushIdempotencyKeyAttribute] = item.IdempotencyKey;
        await repo.AddAsync(order, ct).ConfigureAwait(false);

        AssetFeatureMutationItem mutation;
        try
        {
            mutation = PoleCensusSlotOccupancyMutationFactory.BuildMutation(order);
        }
        catch (InvalidOperationException ex)
        {
            return new PushServiceOrderResult(order.Id, Success: false, Error: $"Census recorded, but slot-occupancy projection failed: {ex.Message}");
        }

        return await WriteBackToPoleAsync(order, mutation, geoCoreClient, scopedGeoCoreClient, timeProvider, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the census's slot occupancy onto its pole under the pole's owner (XD01-670): the pole as the census
    /// organization sees it, its own organization (none for a shared pole) the one the batch names. A pole that
    /// organization can't see, or a kernel that refuses or can't be reached, is the census item's error.
    /// </summary>
    private static async Task<PushServiceOrderResult> WriteBackToPoleAsync(
        ServiceOrder order, AssetFeatureMutationItem mutation, IGeoCoreClient geoCoreClient,
        IOrganizationScopedGeoCoreClient scopedGeoCoreClient, TimeProvider timeProvider, CancellationToken ct)
    {
        try
        {
            var pole = await scopedGeoCoreClient.GetFeatureAsync(order.OrganizationId, mutation.FeatureId, ct).ConfigureAwait(false);
            if (pole is null)
            {
                return new PushServiceOrderResult(order.Id, Success: false,
                    Error: $"Census recorded, but its pole '{mutation.FeatureId}' is not visible to the census organization; the slot occupancy was not written.");
            }

            var batch = AssetMutationBatchRequestedEvent.Create(
                catalogInstanceId: "default",
                organizationId: pole.Properties.OrganizationId,
                requestedByService: "GeoAssets.FieldService.Server",
                performedByUserId: order.CreatedBy,
                mutations: [mutation],
                timeProvider: timeProvider,
                sourceOrderId: order.Id,
                sourceOrderTypeId: order.OrderTypeId);

            await geoCoreClient.ExecuteAssetDeltaBatchAsync(batch, ct).ConfigureAwait(false);
            return new PushServiceOrderResult(order.Id, Success: true, Error: null);
        }
        catch (Exception ex) when (IsKernelFailure(ex, ct))
        {
            return new PushServiceOrderResult(order.Id, Success: false,
                Error: $"Census recorded, but the slot-occupancy write-back failed: {ex.Message}");
        }
    }

    /// <summary>The kernel refused the census's read or write (<see cref="HttpRequestException"/>, a 403's
    /// <see cref="UnauthorizedAccessException"/>) or didn't answer in time — not the caller's own cancellation.</summary>
    private static bool IsKernelFailure(Exception exception, CancellationToken ct) => exception switch
    {
        HttpRequestException or UnauthorizedAccessException => true,
        OperationCanceledException => !ct.IsCancellationRequested,
        _ => false,
    };
}
