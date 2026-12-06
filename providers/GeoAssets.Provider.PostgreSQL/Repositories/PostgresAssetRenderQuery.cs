using System.Text.Json;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Rendering;
using GeoAssets.Core.Services;
using GeoAssets.Persistence.Postgres.Interceptors;
using GeoAssets.Provider.PostgreSQL.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using NetTopologySuite.Geometries;
using Npgsql;

namespace GeoAssets.Provider.PostgreSQL.Repositories;

/// <summary>
/// The PostGIS pushdown of <see cref="IAssetRenderQuery"/> (XD01-372): one <c>ST_Intersects</c> query per tile that
/// projects only what drawing needs — id, name, asset type, layer override, custom attributes (the layer-rule inputs) and
/// geometry; no topology. <see cref="RenderQueryOptions"/> runs in the SQL too (XD01-430): the asset type, the zoom's
/// hidden types (<see cref="ZoomRangeQueries"/>) and <c>ORDER BY "Id" COLLATE "C" LIMIT</c>
/// <see cref="RenderQueryOptions.MaxCount"/>. Tenant-scoped like <see cref="PostgresAssetSpatialQuery"/>: each read runs in a transaction
/// stamped by <see cref="TenantTransactionInterceptor"/> on a <see cref="GeoAssetsDbContext"/> built for the request's
/// <see cref="ITenantContext"/>, reading its organization's features plus the shared ones, plus what the request's
/// <see cref="IFeatureReadGrants"/> adds (XD01-497: a granted organization's features, or those of its grant's scopes).
/// Colors come from
/// <see cref="RenderStyle"/> over the request's catalog (<paramref name="styling"/>).
///
/// <para><b>Cancellation.</b> Map clients cancel tile requests freely, often while a connection is still being opened;
/// handing that token to Npgsql can abort a connection mid-handshake and spoil its pool slot. A request already cancelled
/// returns nothing without touching the database; otherwise the query runs under its own <see cref="QueryTimeout"/>.</para>
/// </summary>
public sealed class PostgresAssetRenderQuery : IAssetRenderQuery
{
    /// <summary>The longest a render query may run.</summary>
    public static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The custom attribute <see cref="IScopeableResource.ScopeId"/> reads on a <see cref="GeoFeature"/>.</summary>
    private const string ScopeAttributeKey = "scopeId";

    private static readonly JsonSerializerOptions AttributeJson = new(JsonSerializerDefaults.Web);

    private readonly DbContextOptions<GeoAssetsDbContext> _dbOptions;
    private readonly ITenantContext _tenantContext;
    private readonly IAssetProvider _styling;
    private readonly TimeProvider _timeProvider;
    private readonly IFeatureReadGrants? _readGrants;

    /// <param name="dbOptions">Options for the per-read contexts.</param>
    /// <param name="tenantContext">The request's tenant; <c>null</c> = none (the shared features only).</param>
    /// <param name="styling">The request's catalog, whose asset types, layers and rules color the features.</param>
    /// <param name="timeProvider">The query timeout's clock.</param>
    /// <param name="readGrants">What the request may read of other organizations (XD01-497); <c>null</c> = nothing.</param>
    public PostgresAssetRenderQuery(
        DbContextOptions<GeoAssetsDbContext> dbOptions,
        ITenantContext? tenantContext,
        IAssetProvider styling,
        TimeProvider timeProvider,
        IFeatureReadGrants? readGrants = null)
    {
        ArgumentNullException.ThrowIfNull(dbOptions);
        ArgumentNullException.ThrowIfNull(styling);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _tenantContext = tenantContext ?? NullTenantContext.Instance;
        _dbOptions = new DbContextOptionsBuilder<GeoAssetsDbContext>(dbOptions)
            .AddInterceptors(new TenantTransactionInterceptor(_tenantContext))
            .Options;
        _styling = styling;
        _timeProvider = timeProvider;
        _readGrants = readGrants;
    }

    public async Task<IReadOnlyList<RenderableFeature>> GetRenderableAsync(BoundingBox bbox, RenderQueryOptions options, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (ct.IsCancellationRequested || options.MaxCount <= 0) return [];

        var envelope = Envelope(bbox);
        var scope = await ScopeAsync(ct).ConfigureAwait(false);
        if (ct.IsCancellationRequested) return [];

        var rows = await ReadAsync(
            scope,
            async (db, token) =>
            {
                var hidden = await ZoomRangeQueries.HiddenAssetTypeIdsAsync(db, options.Zoom, token).ConfigureAwait(false);
                var query = Visible(db, scope).AsNoTracking().WithoutAssetTypes(hidden).Where(e => e.Geom != null && e.Geom.Intersects(envelope));
                if (!string.IsNullOrEmpty(options.AssetTypeId))
                    query = query.Where(e => e.AssetTypeId == options.AssetTypeId);

                return await query
                    .OrderBy(e => EF.Functions.Collate(e.Id, "C"))
                    .Take(options.MaxCount)
                    .Select(e => new RenderInputs(e.Id, e.Name, e.AssetTypeId, e.LayerId, e.CustomAttributesJson, e.Geom!))
                    .ToListAsync(token)
                    .ConfigureAwait(false);
            }).ConfigureAwait(false);

        var style = RenderStyle.Of(_styling);
        return [.. rows.Select(r => Renderable(r, style))];
    }

    public async Task<IReadOnlyList<FeatureInfo>> GetFeatureInfoAsync(BoundingBox bbox, int maxCount, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || maxCount <= 0) return [];

        var envelope = Envelope(bbox);
        var scope = await ScopeAsync(ct).ConfigureAwait(false);
        if (ct.IsCancellationRequested) return [];

        return await ReadAsync(
            scope,
            async (db, token) => (IReadOnlyList<FeatureInfo>)await Visible(db, scope)
                .AsNoTracking()
                .Where(e => e.Geom != null && e.Geom.Intersects(envelope))
                .OrderBy(e => EF.Functions.Collate(e.Id, "C"))
                .Take(maxCount)
                .Select(e => new FeatureInfo(e.Id, e.Name, e.AssetTypeId, e.Description))
                .ToListAsync(token)
                .ConfigureAwait(false)).ConfigureAwait(false);
    }

    private async Task<T> ReadAsync<T>(FeatureReadScope scope, Func<GeoAssetsDbContext, CancellationToken, Task<T>> read)
    {
        using var timeout = new CancellationTokenSource(QueryTimeout, _timeProvider);
        var db = new GeoAssetsDbContext(_dbOptions, _tenantContext);
        await using (db.ConfigureAwait(false))
        {
            // The transaction exists for the transaction-local stamps (TenantTransactionInterceptor's, the scope's grants);
            // this is a single read.
            var transaction = await db.Database.BeginTransactionAsync(timeout.Token).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                await scope.StampAsync(
                    (NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction)transaction.GetDbTransaction(), timeout.Token)
                    .ConfigureAwait(false);
                var result = await read(db, timeout.Token).ConfigureAwait(false);
                await transaction.CommitAsync(timeout.Token).ConfigureAwait(false);
                return result;
            }
        }
    }

    private async Task<FeatureReadScope> ScopeAsync(CancellationToken ct)
    {
        IReadOnlyList<FeatureReadGrant> grants = _readGrants is null ? [] : await _readGrants.GetAsync(ct).ConfigureAwait(false);
        return FeatureReadScope.Of(_tenantContext.CurrentOrganizationId, grants);
    }

    /// <summary>
    /// The rows the caller sees: its organization's plus the shared (<see cref="Guid.Empty"/>) ones — the context's own
    /// query filter matches the tenant's organization alone, so it is replaced by that union, as an organization's
    /// <see cref="PostgresAssetProvider"/> does; without an organization, the filter's shared rows. A grant
    /// (<paramref name="scope"/>, XD01-497) adds a granted organization's rows, or those whose indexed <c>scopeId</c>
    /// attribute is one of its grant's scopes.
    /// </summary>
    private IQueryable<Entities.GeoEntityRow> Visible(GeoAssetsDbContext db, FeatureReadScope scope)
    {
        if (scope.IsWidened)
        {
            var organizations = scope.Organizations;
            var scopedOrganizations = scope.ScopedOrganizations;
            var scopedKeys = scope.ScopedKeys;
            return db.GeoEntities.IgnoreQueryFilters().Where(e =>
                organizations.Contains(e.OrganizationId)
                || (scopedOrganizations.Contains(e.OrganizationId) && db.GeoEntityAttributes.Any(a =>
                    a.EntityId == e.Id && a.Key == ScopeAttributeKey && scopedKeys.Contains(e.OrganizationId.ToString() + "|" + a.Value))));
        }

        var organizationId = _tenantContext.CurrentOrganizationId;
        return organizationId == Guid.Empty
            ? db.GeoEntities
            : db.GeoEntities.IgnoreQueryFilters().Where(e => e.OrganizationId == organizationId || e.OrganizationId == Guid.Empty);
    }

    private static RenderableFeature Renderable(RenderInputs row, RenderStyle style)
    {
        var feature = new GeoFeature
        {
            Id = row.Id,
            Properties = new GeoFeatureProperties
            {
                Name = row.Name,
                AssetTypeId = row.AssetTypeId,
                LayerId = row.LayerId?.ToString() ?? string.Empty,
                CustomAttributes = JsonSerializer.Deserialize<Dictionary<string, string>>(row.CustomAttributesJson, AttributeJson) ?? [],
            },
        };

        return new RenderableFeature(row.Id, row.Name, row.AssetTypeId, GeoGeometry.FromNts(row.Geom), style.ColorOf(feature));
    }

    private static Geometry Envelope(BoundingBox bbox)
    {
        var factory = new GeometryFactory(new PrecisionModel(), 4326);
        var envelope = factory.ToGeometry(new Envelope(bbox.MinLon, bbox.MaxLon, bbox.MinLat, bbox.MaxLat));
        envelope.SRID = 4326;
        return envelope;
    }

    private sealed record RenderInputs(
        string Id, string Name, string AssetTypeId, Guid? LayerId, string CustomAttributesJson, Geometry Geom);
}
