namespace GeoAssets.Provider.PostgreSQL.Repositories;

/// <summary>
/// The feature caches of this process that another replica's committed writes make stale (XD01-508) —
/// <see cref="PostgresOrganizationAssetCatalogs"/>'s shared catalog and organization catalogs. Every method touches only
/// what this process has loaded: a catalog never used here stays unloaded, and its first use reads it fresh.
/// </summary>
public interface IFeatureCacheRefresh
{
    /// <summary>
    /// Re-reads <paramref name="featureIds"/> of <paramref name="organizationId"/>'s scope (<see cref="Guid.Empty"/> = the
    /// shared features) into its cache: replaced, added, or removed when the database no longer holds them.
    /// </summary>
    Task RefreshFeaturesAsync(Guid organizationId, IReadOnlyCollection<string> featureIds, CancellationToken ct);

    /// <summary>Re-reads <paramref name="organizationId"/>'s whole scope (<see cref="Guid.Empty"/> = the shared features).</summary>
    Task RefreshScopeAsync(Guid organizationId, CancellationToken ct);

    /// <summary>Re-reads every loaded scope (announcements may have been missed); answers how many were re-read.</summary>
    Task<int> ReconcileAsync(CancellationToken ct);
}
