using GeoAssets.Core.Classification;
using GeoAssets.Core.Interfaces;
using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Provider.PostgreSQL.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GeoAssets.Provider.PostgreSQL;

public static class PostgresAttributeClassificationServiceExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresAttributeClassificationQuery"/> as the host's <see cref="IAttributeClassificationQuery"/>
    /// (XD01-502), replacing any earlier registration: scoped, so each request's <see cref="ITenantContext"/> scopes its
    /// reads, with the request's <see cref="IFeatureReadGrants"/> when the host registers them (XD01-497).
    /// </summary>
    public static IServiceCollection AddPostgresAttributeClassificationQuery(this IServiceCollection services, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        // No EnableRetryOnFailure: each read runs in an explicit transaction, which a retrying strategy rejects.
        var options = new DbContextOptionsBuilder<GeoAssetsDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.UseNetTopologySuite())
            .Options;

        services.RemoveAll<IAttributeClassificationQuery>();
        services.AddScoped<IAttributeClassificationQuery>(sp => new PostgresAttributeClassificationQuery(
            options,
            sp.GetService<ITenantContext>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System,
            sp.GetService<IFeatureReadGrants>()));
        return services;
    }
}
