using System.Text.Json;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;

namespace GeoAssets.Server;

/// <summary>
/// The single-feature writes of a distributor silo (XD01-493, <see cref="SiloTenancy"/>): <c>POST /features</c>,
/// <c>PUT /features/{id}</c> and <c>DELETE /features/{id}</c> decided on — and executed in — the silo's owning
/// organization, whoever the caller is.
/// <list type="bullet">
///   <item><b>Who.</b> <see cref="OrganizationResourceAccess"/> on the owning organization with <c>features:edit</c>
///   (create, update) or <c>features:delete</c>: its members by their permission; another organization's user only through
///   an active <c>OrganizationGrant</c> from it, read from this silo's own identity database, at home or through a role
///   held on the owning organization. A caller without an organization (no claim, no membership, or a token/membership
///   mismatch, XD01-492) is refused. Refused = <c>403</c>, before anything is read.</item>
///   <item><b>Where.</b> A grant narrowed to a <c>ScopeId</c> covers only features whose <c>scopeId</c> is one of its
///   scopes: the created feature, and both the stored and the new version of an updated one (no moving a feature out of
///   a scope). Out of scope = <c>403</c>.</item>
///   <item><b>As whom.</b> The write goes through the owning organization's catalog
///   (<see cref="IOrganizationCatalogFactory.GetForOrganizationAsync"/>), not the caller's: the feature is stamped with the
///   owning organization, the database's row-level security sees that organization, and the tiles it dirties are that
///   organization's (its <c>{v}</c> advances in <c>style.json</c>).</item>
/// </list>
/// An id the owning organization doesn't have is <c>404</c>. <see cref="AccessAsync"/> answers the same decision for a
/// client (<c>GET /features/write-access</c>).
/// </summary>
public static class SiloFeatureWrites
{
    private const string EditPermission = "features:edit";
    private const string DeletePermission = "features:delete";

    /// <summary><c>POST {prefix}/features</c> on a silo.</summary>
    public static async Task<IResult> CreateAsync(
        HttpRequest request, SiloTenancy silo, OrganizationResourceAccess access, IOrganizationCatalogFactory catalogs,
        string prefix, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(silo);
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(catalogs);
        var ct = request.HttpContext.RequestAborted;

        var scope = await access.ResolveAsync(silo.OrganizationId, nameof(GeoFeature), EditPermission, ct).ConfigureAwait(false);
        if (!scope.IsGranted) return Refused("Not authorized to create features in this silo.");

        var feature = await JsonSerializer.DeserializeAsync<GeoFeature>(request.Body, options, ct).ConfigureAwait(false);
        if (feature is null) return Results.BadRequest("Invalid feature.");
        feature.Properties.OrganizationId = silo.OrganizationId;
        if (!scope.Covers(feature)) return Refused("Not authorized to create a feature in this scope.");

        var catalog = await catalogs.GetForOrganizationAsync(silo.OrganizationId, ct).ConfigureAwait(false);
        try
        {
            catalog.Add(feature);
        }
        catch (ForeignGeoFeatureWriteException)
        {
            return Results.NotFound();
        }

        return Results.Created(new Uri($"{prefix}/features/{feature.Id}", UriKind.Relative), null);
    }

    /// <summary><c>PUT {prefix}/features/{id}</c> on a silo.</summary>
    public static async Task<IResult> UpdateAsync(
        string id, HttpRequest request, SiloTenancy silo, OrganizationResourceAccess access, IOrganizationCatalogFactory catalogs,
        JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(silo);
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(catalogs);
        var ct = request.HttpContext.RequestAborted;

        var scope = await access.ResolveAsync(silo.OrganizationId, nameof(GeoFeature), EditPermission, ct).ConfigureAwait(false);
        if (!scope.IsGranted) return Refused("Not authorized to edit features in this silo.");

        var catalog = await catalogs.GetForOrganizationAsync(silo.OrganizationId, ct).ConfigureAwait(false);
        if (catalog.GetById(id) is not { } existing) return Results.NotFound();
        if (!scope.Covers(existing)) return Refused("Not authorized to edit this feature.");

        var feature = await JsonSerializer.DeserializeAsync<GeoFeature>(request.Body, options, ct).ConfigureAwait(false);
        if (feature is null) return Results.BadRequest("Invalid feature.");
        feature.Id = id;
        feature.Properties.OrganizationId = silo.OrganizationId;
        if (!scope.Covers(feature)) return Refused("Not authorized to move this feature out of its scope.");

        try
        {
            catalog.Update(feature);
        }
        catch (ForeignGeoFeatureWriteException)
        {
            return Results.NotFound();
        }

        return Results.NoContent();
    }

    /// <summary><c>DELETE {prefix}/features/{id}</c> on a silo.</summary>
    public static async Task<IResult> DeleteAsync(
        string id, HttpContext http, SiloTenancy silo, OrganizationResourceAccess access, IOrganizationCatalogFactory catalogs)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(silo);
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(catalogs);
        var ct = http.RequestAborted;

        var scope = await access.ResolveAsync(silo.OrganizationId, nameof(GeoFeature), DeletePermission, ct).ConfigureAwait(false);
        if (!scope.IsGranted) return Refused("Not authorized to delete features in this silo.");

        var catalog = await catalogs.GetForOrganizationAsync(silo.OrganizationId, ct).ConfigureAwait(false);
        if (catalog.GetById(id) is not { } existing) return Results.NotFound();
        if (!scope.Covers(existing)) return Refused("Not authorized to delete this feature.");

        catalog.Delete(id);
        return Results.NoContent();
    }

    /// <summary>
    /// <c>GET {prefix}/features/write-access</c> on a silo: what the caller may create/update and delete, by the same
    /// decision as the writes (<see cref="SiloFeatureWriteAccess"/>), for a client to offer editing only where it will be
    /// accepted.
    /// </summary>
    public static async Task<IResult> AccessAsync(HttpContext http, SiloTenancy silo, OrganizationResourceAccess access)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(silo);
        ArgumentNullException.ThrowIfNull(access);
        var ct = http.RequestAborted;

        var edit = await access.ResolveAsync(silo.OrganizationId, nameof(GeoFeature), EditPermission, ct).ConfigureAwait(false);
        var delete = await access.ResolveAsync(silo.OrganizationId, nameof(GeoFeature), DeletePermission, ct).ConfigureAwait(false);
        return Results.Ok(new SiloFeatureWriteAccess(Describe(edit), Describe(delete)));
    }

    private static FeatureWriteAccess Describe(OrganizationResourceScope scope) =>
        !scope.IsGranted ? FeatureWriteAccess.None
        : new FeatureWriteAccess(true, scope.ScopeIds is { } scopes ? [.. scopes.Order(StringComparer.Ordinal)] : null);

    private static IResult Refused(string reason) =>
        Results.Json(new { reason }, statusCode: StatusCodes.Status403Forbidden);
}
