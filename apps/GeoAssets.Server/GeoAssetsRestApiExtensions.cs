using System.Text.Json;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Core.Models;
using GeoAssets.Core.Rendering;
using GeoAssets.Core.Services;
using Microsoft.AspNetCore.Authorization;

namespace GeoAssets.Server;

/// <summary>
/// Maps GeoAssets REST API endpoints onto any <see cref="IEndpointRouteBuilder"/>.
/// The <see cref="IAssetProvider"/> registered in DI is used to serve all requests.
///
/// Typical host setup:
/// <code>
/// builder.Services.AddServerCatalogPool(builder.Configuration); // GeoAssets:Providers (XD01-371)
/// var app = builder.Build();
/// await app.Services.InitializeCatalogPoolAsync();
/// app.MapGeoAssetsApi();
/// </code>
/// (the catalogs are built and pre-warmed before the host starts serving requests — XD01-173;
/// see <c>CatalogPool</c>'s own doc comment)
///
/// CORS: add <c>builder.Services.AddCors()</c> and <c>app.UseCors()</c> on the host
/// when the Blazor WASM client is served from a different origin.
///
/// Every endpoint requires the matching <c>features:read</c>/<c>features:edit</c>/
/// <c>features:delete</c> <c>AppPermission</c> (XD01-15) via <c>AddGeoAuthorizationPolicyBridge()</c>
/// (XD01-13) — reads need <c>features:read</c>, creates/updates need <c>features:edit</c>,
/// deletes (including the bulk "clear all" endpoint) need <c>features:delete</c>.
///
/// The single-resource endpoints (<c>GET/PUT/DELETE /features/{id}</c>,
/// <c>DELETE /asset-types/{id}</c>) additionally run <see cref="OrgResourceAuthorizationHandler"/>
/// (XD01-21) once the resource is loaded — this subject-only gate answers "can this user
/// act on features at all"; the resource-based check that follows answers "can this user
/// act on *this* feature", scoped by owning organization / cross-org grant. Bulk/list
/// endpoints (no single loaded resource) and creates (no existing resource to check
/// ownership of) only run the subject-only gate.
///
/// Organization-scoped writes (XD01-340): with the host's organization catalogs
/// (<c>OrganizationAssetCatalog</c>), creates, bulk adds and loads are stamped with the caller's
/// organization, whatever the body states. A caller with an organization that <c>PUT</c>s an id it
/// cannot see gets 404, and any write the provider refuses for naming another organization's
/// feature (<see cref="ForeignGeoFeatureWriteException"/>) is answered 404 with nothing written —
/// another organization's ids are never disclosed.
/// </summary>
public static class GeoAssetsRestApiExtensions
{
    /// <summary>Upper bound on features returned by <c>GET /features/bounds</c> for a single
    /// request — a large viewport over a dense dataset otherwise has no ceiling on response
    /// size (observed: ~15.9MB for one bbox during XD01-159's audit). Same order of magnitude
    /// as <c>WfsProviderFactory.DefaultMaxFeatures</c>'s existing per-request cap convention. Also the cap of
    /// <c>GET /organizations/{organizationId}/reference-features</c> (XD01-330).</summary>
    internal const int MaxBoundsFeatureCount = 10_000;

    /// <summary>
    /// The most features one <c>POST /features/query</c> returns (XD01-479), a larger <c>take</c> clamped to it: WFS
    /// GetFeature's page cap (<see cref="WfsEndpointExtensions.MaxFeaturesPerPage"/>), so the kernel's paged reads share
    /// one ceiling.
    /// </summary>
    public const int MaxQueryTake = WfsEndpointExtensions.MaxFeaturesPerPage;

    /// <summary>
    /// The most features one <c>POST /features/query</c> counts (XD01-479): the request's <c>countLimit</c> is clamped to it
    /// and applied when absent, so a client never forces an exact count over a whole large catalog — WFS GetFeature's
    /// <c>numberMatched</c> bound (<see cref="WfsEndpointExtensions.MaxNumberMatched"/>). When more match, the response's
    /// <see cref="PagedResult{T}.TotalCountCapped"/> is <c>true</c> and its <c>totalCount</c> the limit + 1.
    /// </summary>
    public const int MaxQueryCountLimit = WfsEndpointExtensions.MaxNumberMatched;

    /// <summary>
    /// The kernel's asset endpoints under <paramref name="prefix"/>, with the WFS alias. The WMS alias
    /// (<c>{prefix}/wms</c>) renders straight from PostGIS, so the PostgreSQL spatial module maps it (XD01-359); the GIS
    /// export (<c>{prefix}/export/gis/v1</c>) projects through a vertical's projector, so it is the NeutralOperator
    /// vertical's to map — never the kernel's (XD01-404 removed the kernel-hosted module that did).
    /// </summary>
    public static IEndpointRouteBuilder MapGeoAssetsApi(
        this IEndpointRouteBuilder routes,
        string prefix = "/api/geoassets")
    {
        // Compact JSON (XD01-430): indentation only added bytes to every body, the bounds read's largest of all.
        var opts = GeoJsonSerializer.CompactOptions;

        MapFeaturesApi(routes, prefix, opts);
        MapAssetTypesApi(routes, prefix, opts);
        MapLayersApi(routes, prefix, opts);
        MapMutationBatchesApi(routes, prefix, opts);
        ReferenceFeaturesRestApiExtensions.MapReferenceFeaturesApi(routes, prefix, opts);

        // WFS 2.0 handler mounted under the same CORS-configured prefix so Blazor WASM clients can
        // reach it without separate CORS origin entries. External OGC clients can also use the
        // standalone /wfs route.
        routes.MapWfsApi(route: $"{prefix}/wfs");

        return routes;
    }

    private static void MapFeaturesApi(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        MapFeatureReads(routes, prefix, opts);
        MapFeatureTopologyReads(routes, prefix, opts);
        MapFeatureWrites(routes, prefix, opts);
    }

    private static void MapFeatureReads(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        routes.MapGet($"{prefix}/features", (IAssetProvider provider) =>
            Results.Json(provider.GetAll(), opts))
            .RequireAuthorization("features:read");

        // XD01-479: one bounded page (take ≤ MaxQueryTake, counted up to MaxQueryCountLimit), and the request's abort token
        // reaches the store's query.
        routes.MapPost($"{prefix}/features/query", async (HttpRequest req, IAssetProvider provider, CancellationToken ct) =>
        {
            var query = await JsonSerializer.DeserializeAsync<AssetQuery>(req.Body, opts, ct).ConfigureAwait(false);
            if (query is null) return Results.BadRequest("Invalid query.");
            var page = await QueryBoundedPageAsync(provider, query, ct).ConfigureAwait(false);
            return Results.Json(page, opts);
        })
            .RequireAuthorization("features:read");

        // XD01-430: the zoom the map sends (XD01-429) leaves out the asset types it does not draw, and the cap is the
        // query's LIMIT (the first features by ordinal id) — never every match read and mapped, then cut.
        routes.MapGet($"{prefix}/features/bounds",
            async (double minLon, double minLat, double maxLon, double maxLat, int? zoom, IAssetProvider provider, HttpContext http, CancellationToken ct) =>
            {
                var viewport = new ViewportQuery(new BoundingBox(minLon, minLat, maxLon, maxLat), zoom);
                var features = await provider.GetInViewportAsync(viewport, MaxBoundsFeatureCount, ct).ConfigureAwait(false);
                if (http.RequestServices.GetService<SiloFeatureReads>() is { } granted)
                    features = WithGranted(features, await granted.InViewportAsync(viewport, MaxBoundsFeatureCount, ct).ConfigureAwait(false));
                return Results.Json(features, opts);
            })
            .RequireAuthorization("features:read");

        // XD01-497: on a silo, a feature of the owning organization the caller's grant reaches, when its own catalog has none.
        routes.MapGet($"{prefix}/features/{{id}}", async (
            string id, IAssetProvider provider, IAuthorizationService authz, HttpContext http) =>
        {
            var f = provider.GetById(id);
            if (f is null && http.RequestServices.GetService<SiloFeatureReads>() is { } granted)
                f = await granted.FindAsync(id, http.RequestAborted).ConfigureAwait(false);
            if (f is null) return Results.NotFound();

            var result = await authz.AuthorizeAsync(http.User, f, new OrgResourceRequirement("features:read")).ConfigureAwait(false);
            if (!result.Succeeded)
                return Results.Json(new { reason = "Not authorized to read this feature." },
                    statusCode: StatusCodes.Status403Forbidden);

            return Results.Json(f, opts);
        })
            .RequireAuthorization("features:read");
    }

    /// <summary>
    /// <paramref name="own"/> with <paramref name="granted"/> added (XD01-497): one feature per id, the first
    /// <see cref="MaxBoundsFeatureCount"/> by ordinal id, as the bounds read cuts them.
    /// </summary>
    private static IReadOnlyList<GeoFeature> WithGranted(IReadOnlyList<GeoFeature> own, IReadOnlyList<GeoFeature> granted) =>
        granted.Count == 0
            ? own
            : [.. own.Concat(granted).DistinctBy(f => f.Id, StringComparer.Ordinal).OrderBy(f => f.Id, StringComparer.Ordinal).Take(MaxBoundsFeatureCount)];

    /// <summary>
    /// <paramref name="query"/> as one page of at most <see cref="MaxQueryTake"/> features from a non-negative skip, counted
    /// up to <see cref="MaxQueryCountLimit"/> or the client's lower <c>countLimit</c>: the total is exact while at most that
    /// many match, and beyond it the limit + 1 with <see cref="PagedResult{T}.TotalCountCapped"/> set.
    /// </summary>
    private static async Task<PagedResult<GeoFeature>> QueryBoundedPageAsync(IAssetProvider provider, AssetQuery query, CancellationToken ct)
    {
        var countLimit = Math.Clamp(query.CountLimit ?? MaxQueryCountLimit, 0, MaxQueryCountLimit);
        var page = await provider.GetPageAsync(query with
        {
            CountLimit = countLimit,
            Skip = Math.Max(0, query.Skip),
            Take = Math.Clamp(query.Take, 0, MaxQueryTake),
        }, ct).ConfigureAwait(false);

        return page.TotalCount > countLimit
            ? page with { TotalCount = countLimit + 1, TotalCountCapped = true }
            : page;
    }

    private static void MapFeatureTopologyReads(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        routes.MapGet($"{prefix}/features/{{id}}/topology/neighbors", async (
            string id,
            string? kind,
            string? targetAssetTypeId,
            bool? idsOnly,
            IAssetProvider provider,
            IAuthorizationService authz,
            HttpContext http) =>
        {
            var f = provider.GetById(id);
            if (f is null) return Results.NotFound();

            var result = await authz.AuthorizeAsync(http.User, f, new OrgResourceRequirement("features:read")).ConfigureAwait(false);
            if (!result.Succeeded)
                return Results.Json(new { reason = "Not authorized to read this feature." },
                    statusCode: StatusCodes.Status403Forbidden);

            var neighbors = provider.GetNeighbors(id, kind, targetAssetTypeId);
            if (idsOnly == true)
                return Results.Json(neighbors.Select(n => n.Id).ToList(), opts);

            return Results.Json(neighbors, opts);
        })
            .RequireAuthorization("features:read");

        routes.MapPost($"{prefix}/features/topology/neighbors-batch", async (
            HttpRequest req, IAssetProvider provider) =>
        {
            var batch = await JsonSerializer.DeserializeAsync<TopologyNeighborsBatchRequest>(req.Body, opts).ConfigureAwait(false);
            if (batch is null) return Results.BadRequest("Invalid batch request.");

            var result = new Dictionary<string, IReadOnlyList<string>>(batch.FeatureIds.Count, StringComparer.Ordinal);
            foreach (var id in batch.FeatureIds)
            {
                var neighbors = provider.GetNeighbors(id, batch.Kind, batch.TargetAssetTypeId);
                result[id] = [.. neighbors.Select(n => n.Id)];
            }

            return Results.Json(result, opts);
        })
            .RequireAuthorization("features:read");
    }

    private static void MapFeatureWrites(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        // A distributor silo (XD01-493): the single-feature writes are decided on, and executed in, its owning organization.
        if (routes.ServiceProvider.GetService<SiloTenancy>() is { } silo)
            MapSiloFeatureWrites(routes, prefix, opts, silo);
        else
            MapSingleFeatureWrites(routes, prefix, opts);
        MapBulkFeatureWrites(routes, prefix, opts);
    }

    private static void MapSingleFeatureWrites(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        routes.MapPost($"{prefix}/features", async (HttpRequest req, IAssetProvider provider) =>
        {
            var feature = await JsonSerializer.DeserializeAsync<GeoFeature>(req.Body, opts).ConfigureAwait(false);
            if (feature is null) return Results.BadRequest("Invalid feature.");
            provider.Add(feature);
            return Results.Created(new Uri($"{prefix}/features/{feature.Id}", UriKind.Relative), null);
        })
            .RequireAuthorization("features:edit");

        routes.MapPut($"{prefix}/features/{{id}}", async (
            string id, HttpRequest req, IAssetProvider provider, IAuthorizationService authz, HttpContext http) =>
        {
            var existing = provider.GetById(id);

            // An organization's caller updates only a feature it can see (XD01-340): another
            // organization's id is answered as unknown, so it is neither overwritten nor disclosed.
            if (existing is null && CallersOrganization(http) != Guid.Empty)
                return Results.NotFound();

            if (existing is not null)
            {
                var result = await authz.AuthorizeAsync(http.User, existing, new OrgResourceRequirement("features:edit")).ConfigureAwait(false);
                if (!result.Succeeded)
                    return Results.Json(new { reason = "Not authorized to edit this feature." },
                        statusCode: StatusCodes.Status403Forbidden);
            }

            var feature = await JsonSerializer.DeserializeAsync<GeoFeature>(req.Body, opts).ConfigureAwait(false);
            if (feature is null) return Results.BadRequest("Invalid feature.");
            feature.Id = id;
            try
            {
                provider.Update(feature);
            }
            catch (ForeignGeoFeatureWriteException)
            {
                return Results.NotFound();
            }

            return Results.NoContent();
        })
            .RequireAuthorization("features:edit");

        routes.MapDelete($"{prefix}/features/{{id}}", async (
            string id, IAssetProvider provider, IAuthorizationService authz, HttpContext http) =>
        {
            var existing = provider.GetById(id);
            if (existing is not null)
            {
                var result = await authz.AuthorizeAsync(http.User, existing, new OrgResourceRequirement("features:delete")).ConfigureAwait(false);
                if (!result.Succeeded)
                    return Results.Json(new { reason = "Not authorized to delete this feature." },
                        statusCode: StatusCodes.Status403Forbidden);
            }

            provider.Delete(id);
            return Results.NoContent();
        })
            .RequireAuthorization("features:delete");
    }

    /// <summary>
    /// The single-feature writes on a silo (<see cref="SiloFeatureWrites"/>). The route asks only for an authenticated
    /// caller: <see cref="OrganizationResourceAccess"/> decides with the permission held at home or on the owning
    /// organization (a scoped-role grant's), which a home-permission route policy would refuse first.
    /// </summary>
    private static void MapSiloFeatureWrites(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts, SiloTenancy silo)
    {
        routes.MapGet($"{prefix}/features/write-access", (HttpContext http, OrganizationResourceAccess access) =>
                SiloFeatureWrites.AccessAsync(http, silo, access))
            .RequireAuthorization();

        routes.MapPost($"{prefix}/features", (HttpRequest req, OrganizationResourceAccess access, IOrganizationCatalogFactory catalogs) =>
                SiloFeatureWrites.CreateAsync(req, silo, access, catalogs, prefix, opts))
            .RequireAuthorization();

        routes.MapPut($"{prefix}/features/{{id}}", (string id, HttpRequest req, OrganizationResourceAccess access, IOrganizationCatalogFactory catalogs) =>
                SiloFeatureWrites.UpdateAsync(id, req, silo, access, catalogs, opts))
            .RequireAuthorization();

        routes.MapDelete($"{prefix}/features/{{id}}", (string id, HttpContext http, OrganizationResourceAccess access, IOrganizationCatalogFactory catalogs) =>
                SiloFeatureWrites.DeleteAsync(id, http, silo, access, catalogs))
            .RequireAuthorization();
    }

    private static void MapBulkFeatureWrites(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        routes.MapPost($"{prefix}/features/bulk", async (HttpRequest req, IAssetProvider provider) =>
        {
            var features = await JsonSerializer.DeserializeAsync<GeoFeature[]>(req.Body, opts).ConfigureAwait(false) ?? [];
            try
            {
                provider.AddRange(features);
            }
            catch (ForeignGeoFeatureWriteException)
            {
                return Results.NotFound();
            }

            return Results.NoContent();
        })
            .RequireAuthorization("features:edit");

        routes.MapPost($"{prefix}/features/load", async (HttpRequest req, IAssetProvider provider) =>
        {
            var features = await JsonSerializer.DeserializeAsync<GeoFeature[]>(req.Body, opts).ConfigureAwait(false) ?? [];
            try
            {
                provider.LoadAll(features);
            }
            catch (ForeignGeoFeatureWriteException)
            {
                return Results.NotFound();
            }

            return Results.NoContent();
        })
            .RequireAuthorization("features:edit");

        routes.MapDelete($"{prefix}/features", (IAssetProvider provider) =>
        {
            provider.Clear();
            return Results.NoContent();
        })
            .RequireAuthorization("features:delete");
    }

    /// <summary>The request's organization (<see cref="ITenantContext"/>); <see cref="Guid.Empty"/> when it has none or none is registered.</summary>
    private static Guid CallersOrganization(HttpContext http) =>
        http.RequestServices.GetService<ITenantContext>()?.CurrentOrganizationId ?? Guid.Empty;

    /// <summary>
    /// Applies an <see cref="AssetMutationBatchRequestedEvent"/> atomically against
    /// <see cref="IAssetProvider"/> (XD01-229) — the apply side of the outbox-dispatched batch
    /// <c>InspectionCommitService</c> (XD01-228) stages from <c>GeoAssets.FieldService.Server</c>.
    /// Idempotent by <see cref="AssetMutationBatchRequestedEvent.BatchId"/>: a redelivered batch
    /// returns the original <see cref="AssetBatchAppliedEvent"/> without re-applying anything —
    /// see <see cref="AssetMutationBatchApplier"/>'s own doc comment for why this is
    /// <c>BatchId</c>-keyed rather than per-item optimistic concurrency.
    /// </summary>
    private static void MapMutationBatchesApi(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        // XD01-500: applied whole or not at all, under the caller's organization (MutationBatchRequests).
        routes.MapPost($"{prefix}/mutation-batches", (HttpRequest req) => MutationBatchRequests.ApplyAsync(req.HttpContext, opts))
            .RequireAuthorization("features:edit");
    }

    private static void MapAssetTypesApi(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        routes.MapGet($"{prefix}/asset-types", (IAssetProvider provider) =>
            Results.Json(provider.GetAssetTypes(), opts))
            .RequireAuthorization("features:read");

        routes.MapPost($"{prefix}/asset-types", async (HttpRequest req, IAssetProvider provider) =>
        {
            var assetType = await JsonSerializer.DeserializeAsync<AssetType>(req.Body, opts).ConfigureAwait(false);
            if (assetType is null) return Results.BadRequest("Invalid asset type.");
            if (AssetTypeZoomRange.FindDefect(assetType.MinZoom, assetType.MaxZoom) is { } zoomDefect)
                return Results.BadRequest($"Invalid asset type zoom range: {zoomDefect}.");
            if (AssetTypeRoles.FindDefect(assetType.Roles) is { } roleDefect)
                return Results.BadRequest($"Invalid asset type roles: {roleDefect}.");
            provider.AddAssetType(assetType);
            return Results.Created(new Uri($"{prefix}/asset-types/{assetType.Id}", UriKind.Relative), null);
        })
            .RequireAuthorization("features:edit");

        routes.MapDelete($"{prefix}/asset-types/{{id}}", async (
            Guid id, IAssetProvider provider, IAuthorizationService authz, HttpContext http) =>
        {
            var existing = provider.GetAssetTypes().FirstOrDefault(t => t.Id == id);
            if (existing is not null)
            {
                var result = await authz.AuthorizeAsync(http.User, existing, new OrgResourceRequirement("features:delete")).ConfigureAwait(false);
                if (!result.Succeeded)
                    return Results.Json(new { reason = "Not authorized to delete this asset type." },
                        statusCode: StatusCodes.Status403Forbidden);
            }

            provider.DeleteAssetType(id);
            return Results.NoContent();
        })
            .RequireAuthorization("features:delete");

        // XD01-502: class breaks and counts of one custom attribute, pushed down to the store — never the catalog.
        routes.MapPost($"{prefix}/asset-types/{{assetTypeId}}/classify", (string assetTypeId, HttpRequest req) =>
            AttributeClassificationRequests.ClassifyAsync(req.HttpContext, assetTypeId, opts))
            .RequireAuthorization("features:read")
            .WithoutOrganizationCatalogWarmup();
    }

    /// <summary>
    /// Layer / layer-rule routes (XD01-153), mirroring <see cref="MapAssetTypesApi"/>. Unlike
    /// <c>DELETE /asset-types/{id}</c> these run the subject-only policy gate alone:
    /// <see cref="Layer"/> and <see cref="LayerRule"/> carry no owning organization, so there is
    /// no resource for <see cref="OrgResourceAuthorizationHandler"/> to evaluate.
    /// </summary>
    private static void MapLayersApi(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        MapLayerRoutes(routes, prefix, opts);
        MapLayerRuleRoutes(routes, prefix, opts);
    }

    private static void MapLayerRoutes(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        routes.MapGet($"{prefix}/layers", (IAssetProvider provider) =>
            Results.Json(provider.GetLayers(), opts))
            .RequireAuthorization("features:read");

        routes.MapPost($"{prefix}/layers", async (HttpRequest req, IAssetProvider provider) =>
        {
            var layer = await JsonSerializer.DeserializeAsync<Layer>(req.Body, opts).ConfigureAwait(false);
            if (layer is null) return Results.BadRequest("Invalid layer.");
            provider.AddLayer(layer);
            return Results.Created(new Uri($"{prefix}/layers/{layer.Id}", UriKind.Relative), null);
        })
            .RequireAuthorization("features:edit");

        routes.MapDelete($"{prefix}/layers/{{id}}", (Guid id, IAssetProvider provider) =>
        {
            provider.DeleteLayer(id);
            return Results.NoContent();
        })
            .RequireAuthorization("features:delete");
    }

    private static void MapLayerRuleRoutes(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        // IAssetProvider.GetLayerRules is per asset type, but a REST client needs every rule at
        // startup — so the unfiltered form fans out over the provider's asset types.
        routes.MapGet($"{prefix}/layer-rules", (Guid? assetTypeId, IAssetProvider provider) =>
        {
            IReadOnlyList<LayerRule> rules = assetTypeId is { } id
                ? provider.GetLayerRules(id)
                : [.. provider.GetAssetTypes().SelectMany(t => provider.GetLayerRules(t.Id))];
            return Results.Json(rules, opts);
        })
            .RequireAuthorization("features:read");

        routes.MapPost($"{prefix}/layer-rules", async (HttpRequest req, IAssetProvider provider) =>
        {
            var layerRule = await JsonSerializer.DeserializeAsync<LayerRule>(req.Body, opts).ConfigureAwait(false);
            if (layerRule is null) return Results.BadRequest("Invalid layer rule.");
            provider.AddLayerRule(layerRule);
            return Results.Created(new Uri($"{prefix}/layer-rules/{layerRule.Id}", UriKind.Relative), null);
        })
            .RequireAuthorization("features:edit");

        routes.MapDelete($"{prefix}/layer-rules/{{id}}", (Guid id, IAssetProvider provider) =>
        {
            provider.DeleteLayerRule(id);
            return Results.NoContent();
        })
            .RequireAuthorization("features:delete");
    }
}
