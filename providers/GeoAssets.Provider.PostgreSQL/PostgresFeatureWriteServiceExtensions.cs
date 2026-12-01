using GeoAssets.Provider.PostgreSQL.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GeoAssets.Provider.PostgreSQL;

public static class PostgresFeatureWriteServiceExtensions
{
    /// <summary>
    /// Shares this replica's feature writes with every kernel replica over <paramref name="connectionString"/> (the GeoAssets
    /// database) (XD01-508), singletons unless registered: a <see cref="FeatureWriteAnnouncer"/> with a new replica id —
    /// which the PostgreSQL providers, mutation batch applier and bulk importer registered by this package pick up, so
    /// their committed writes are announced inside their transactions — the <see cref="PostgresFeatureWriteFeed"/> as the
    /// <see cref="IFeatureWriteFeed"/> the other replicas' announcements are heard on, and
    /// <see cref="PostgresOrganizationAssetCatalogs"/> (which <see cref="PostgresOrganizationCatalogServiceExtensions.AddPostgresOrganizationAssetCatalogs"/>
    /// must register) as the <see cref="IFeatureCacheRefresh"/> they are applied to.
    /// </summary>
    public static IServiceCollection AddPostgresFeatureWriteSharing(this IServiceCollection services, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.TryAddSingleton(_ => FeatureWriteAnnouncer.ForNewReplica());
        services.TryAddSingleton<IFeatureWriteFeed>(new PostgresFeatureWriteFeed(connectionString));
        services.TryAddSingleton<IFeatureCacheRefresh>(sp => sp.GetRequiredService<PostgresOrganizationAssetCatalogs>());
        return services;
    }
}
