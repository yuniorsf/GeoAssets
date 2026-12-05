using GeoAssets.Provider.PostgreSQL.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GeoAssets.Provider.PostgreSQL;

public static class PostgresTileCellServiceExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresTileCellCompaction"/> over <paramref name="connectionString"/> (the GeoAssets database,
    /// migrated with <c>AddGeoEntityTileCells</c>) as the host's <see cref="ITileCellCompaction"/> (XD01-606), singleton,
    /// unless one is registered.
    /// </summary>
    public static IServiceCollection AddPostgresTileCellCompaction(this IServiceCollection services, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.TryAddSingleton<ITileCellCompaction>(new PostgresTileCellCompaction(connectionString));
        return services;
    }
}
