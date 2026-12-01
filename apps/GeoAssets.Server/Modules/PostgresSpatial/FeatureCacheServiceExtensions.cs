using GeoAssets.Provider.PostgreSQL.Repositories;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GeoAssets.Server.Modules.PostgresSpatial;

public static class FeatureCacheServiceExtensions
{
    /// <summary>
    /// Applies the other kernel replicas' feature writes to this replica's feature caches (XD01-508): <see cref="FeatureCacheSync"/>
    /// over the host's <see cref="IFeatureCacheRefresh"/>, <see cref="FeatureWriteAnnouncer"/> (whose origin it skips) and
    /// <see cref="IFeatureWriteFeed"/> — which the host must register (the <c>postgres-spatial</c> module's
    /// <c>AddPostgresFeatureWriteSharing</c>) — and the <see cref="FeatureCacheListener"/> hosted service that keeps it
    /// subscribed, with <paramref name="options"/> (default <see cref="FeatureCacheSyncOptions.Default"/>) unless registered.
    /// </summary>
    public static IServiceCollection AddFeatureCacheSync(this IServiceCollection services, FeatureCacheSyncOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton((options ?? FeatureCacheSyncOptions.Default).Validated());
        services.TryAddSingleton(sp => new FeatureCacheSync(
            sp.GetRequiredService<IFeatureCacheRefresh>(),
            sp.GetRequiredService<FeatureWriteAnnouncer>().Origin,
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<FeatureCacheSync>>()));
        services.AddHostedService<FeatureCacheListener>();
        return services;
    }
}
