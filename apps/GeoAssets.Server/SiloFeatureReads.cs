using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Rendering;

namespace GeoAssets.Server;

/// <summary>
/// What a distributor silo's caller from another organization may read of the owning organization's features (XD01-497,
/// <see cref="SiloTenancy"/>): the same decision as the silo's writes (<see cref="SiloFeatureWrites"/>), with
/// <c>features:read</c> — <see cref="OrganizationResourceAccess"/> on the owning organization, through an active
/// <c>OrganizationGrant</c> from it read from this silo's own identity database, narrowed to its scopes when the grant
/// names any. The owning organization's own members already read its features as their tenant scope, so for them (and for
/// a caller without access) there is nothing to add.
/// <list type="bullet">
///   <item><b>Tiles and renders</b> read it as the request's <see cref="IFeatureReadGrants"/>: the PostGIS tile source
///   and render query add the granted rows in the same statement, and the tile cache keys on it
///   (<see cref="Tiles.TileScopeResolver"/>), so two callers whose grants differ never share a tile.</item>
///   <item><b><c>GET /features/{id}</c></b> answers a granted feature the caller's own catalog doesn't hold
///   (<see cref="FindAsync"/>); an ungranted or out-of-scope one stays a <c>404</c>, like an unknown id.</item>
///   <item><b><c>GET /features/bounds</c></b> adds the granted features of the box (<see cref="InViewportAsync"/>).</item>
/// </list>
/// The decision is taken once per request.
/// </summary>
public sealed class SiloFeatureReads(
    SiloTenancy silo, OrganizationResourceAccess access, IOrganizationCatalogFactory catalogs, ITenantContext? tenant = null)
    : IFeatureReadGrants
{
    private const string ReadPermission = "features:read";

    private Task<OrganizationResourceScope>? _scope;

    /// <summary>The caller's read access to the owning organization's features; <see cref="OrganizationResourceScope.None"/> when nothing is added.</summary>
    public Task<OrganizationResourceScope> ScopeAsync(CancellationToken ct) => _scope ??= ResolveAsync(ct);

    public async Task<IReadOnlyList<FeatureReadGrant>> GetAsync(CancellationToken ct)
    {
        var scope = await ScopeAsync(ct).ConfigureAwait(false);
        if (!scope.IsGranted) return [];

        var scopes = scope.ScopeIds is { } ids ? (IReadOnlyList<string>)[.. ids.Order(StringComparer.Ordinal)] : null;
        return [new FeatureReadGrant(silo.OrganizationId, scopes)];
    }

    /// <summary>The owning organization's feature <paramref name="id"/> when the caller's grant reaches it; else <c>null</c>.</summary>
    public async Task<GeoFeature?> FindAsync(string id, CancellationToken ct)
    {
        var scope = await ScopeAsync(ct).ConfigureAwait(false);
        if (!scope.IsGranted) return null;

        var catalog = await catalogs.GetForOrganizationAsync(silo.OrganizationId, ct).ConfigureAwait(false);
        return catalog.GetById(id) is { } feature && Reaches(scope, feature) ? feature : null;
    }

    /// <summary>
    /// The owning organization's features in <paramref name="viewport"/> the caller's grant reaches: at most
    /// <paramref name="maxCount"/> read (the first by ordinal id), then those outside its scopes left out.
    /// </summary>
    public async Task<IReadOnlyList<GeoFeature>> InViewportAsync(ViewportQuery viewport, int maxCount, CancellationToken ct)
    {
        var scope = await ScopeAsync(ct).ConfigureAwait(false);
        if (!scope.IsGranted) return [];

        var catalog = await catalogs.GetForOrganizationAsync(silo.OrganizationId, ct).ConfigureAwait(false);
        var features = await catalog.GetInViewportAsync(viewport, maxCount, ct).ConfigureAwait(false);
        return [.. features.Where(f => Reaches(scope, f))];
    }

    private bool Reaches(OrganizationResourceScope scope, GeoFeature feature) =>
        feature.Properties.OrganizationId == silo.OrganizationId && scope.Covers(feature);

    private async Task<OrganizationResourceScope> ResolveAsync(CancellationToken ct)
    {
        // The owning organization's members read its features as their own tenant scope.
        if (tenant?.CurrentOrganizationId == silo.OrganizationId) return OrganizationResourceScope.None;

        return await access.ResolveAsync(silo.OrganizationId, nameof(GeoFeature), ReadPermission, ct).ConfigureAwait(false);
    }
}
