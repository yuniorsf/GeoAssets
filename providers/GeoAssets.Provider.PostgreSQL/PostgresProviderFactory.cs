using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Rendering;
using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Provider.PostgreSQL.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GeoAssets.Provider.PostgreSQL;

/// <summary>
/// Builds <see cref="PostgresAssetProvider"/>s: the host's catalogs through <see cref="PostgresProviderPlugin"/>
/// (XD01-371), and one-off connections such as the GeoJSON importer's — each reporting its committed feature writes' dirty
/// tiles to <paramref name="tileInvalidation"/>, when the host has one (XD01-432), and announcing them to the other kernel
/// replicas through <paramref name="featureWrites"/>, when the host has one (XD01-508).
/// </summary>
public sealed class PostgresProviderFactory(
    ILoggerFactory loggerFactory, TimeProvider timeProvider, ITileInvalidation? tileInvalidation = null, FeatureWriteAnnouncer? featureWrites = null)
    : IPostgresProviderFactory
{
    public IAssetProvider Create(string connectionString)
    {
        var options = new DbContextOptionsBuilder<GeoAssetsDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql
                .UseNetTopologySuite()
                .EnableRetryOnFailure())
            .Options;

        var db     = new GeoAssetsDbContext(options);
        var logger = loggerFactory.CreateLogger<PostgresAssetProvider>();

        // Apply any pending migrations (idempotent) — only when some are pending: EF Core's Migrate creates the history table
        // "if not exists", which needs CREATE on the schema even when it exists, and the hosts' production role, which
        // neither owns the tables nor may create any, finds nothing pending after the migration Job (XD01-601).
        if (db.Database.GetPendingMigrations().Any())
            db.Database.Migrate();

        return new PostgresAssetProvider(db, options, logger, timeProvider, tileInvalidation, featureWrites);
    }

    /// <summary>
    /// Async counterpart to <see cref="Create"/> — migrates (when migrations are pending) and pre-warms the cache before
    /// returning, so the provider's sync read surface (<c>GetAll</c>, <c>GetById</c>, etc.) never
    /// falls through to a blocking DB round trip on first use (XD01-161).
    /// </summary>
    public Task<IAssetProvider> CreateAsync(string connectionString, CancellationToken ct = default) =>
        CreateAsync(connectionString, warmCache: true, ct);

    /// <summary>
    /// <see cref="CreateAsync(string, CancellationToken)"/>, migrating always and pre-warming the cache only when
    /// <paramref name="warmCache"/> is <see langword="true"/> — unwarmed, the first synchronous read loads it.
    /// </summary>
    public async Task<IAssetProvider> CreateAsync(string connectionString, bool warmCache, CancellationToken ct = default)
    {
        var options = new DbContextOptionsBuilder<GeoAssetsDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql
                .UseNetTopologySuite()
                .EnableRetryOnFailure())
            .Options;

        var db     = new GeoAssetsDbContext(options);
        var logger = loggerFactory.CreateLogger<PostgresAssetProvider>();

        // Only when some are pending, as Create does (XD01-601).
        if ((await db.Database.GetPendingMigrationsAsync(ct).ConfigureAwait(false)).Any())
            await db.Database.MigrateAsync(ct).ConfigureAwait(false);

        var provider = new PostgresAssetProvider(db, options, logger, timeProvider, tileInvalidation, featureWrites);
        if (warmCache) await provider.WarmCacheAsync(ct).ConfigureAwait(false);
        return provider;
    }
}
