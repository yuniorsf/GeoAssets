using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Rendering;
using GeoAssets.Core.Services;
using GeoAssets.Persistence.Postgres.Interceptors;
using GeoAssets.Provider.PostgreSQL.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace GeoAssets.Provider.PostgreSQL.Repositories;

/// <summary>
/// The PostGIS <see cref="IVectorTileSource"/> (ADR-002 D6, XD01-432): one statement per tile builds the whole Mapbox
/// Vector Tile in PostgreSQL — <c>ST_TileEnvelope</c> over the GiST-indexed <c>geom_3857</c> column,
/// <c>ST_AsMVTGeom</c> (extent <see cref="Extent"/>, buffer <see cref="Buffer"/>, clipped), <c>ST_AsMVT</c> per layer —
/// and answers its bytes.
///
/// <para><b>Layers.</b> A layer id is an asset type id, as features name their type: the MVT layer of that name holds
/// the features of that type, layers in the request's order. A layer <see cref="ILodPolicy"/> calls
/// <see cref="TileRenderTier.Hidden"/> at the tile's zoom is left out, and so is every feature of an asset type whose
/// own zoom range (<c>MinZoom</c>/<c>MaxZoom</c>) excludes that zoom, filtered in the SQL as
/// <see cref="ZoomRangeQueries"/> does. A <see cref="TileRenderTier.Aggregate"/> layer is a grid of
/// <see cref="AggregateGridSize"/>² cells per tile: one point per non-empty cell, at the mean of its features' centroids,
/// counting the features whose centroid falls in it (each feature counts in one tile per zoom); the centroids are the
/// stored, GiST-indexed <c>geom_3857_centroid</c> column (XD01-457), so an aggregate never reads a feature's geometry.
/// Up to <see cref="CellRollupMaxZoom"/> an aggregate is read from the rollup instead (XD01-606): the tile's cells of
/// <c>geo_entity_tile_cell</c> (level zoom + 6, kept by the <c>AddGeoEntityTileCells</c> migration's triggers) plus the
/// pending changes of <c>geo_entity_tile_cell_change</c> not yet folded into them (<see cref="PostgresTileCellCompaction"/>),
/// at most 4,096 cells per layer whatever the features under the tile; a scope-limited grant's features (no rollup keeps
/// a scope) are counted from their <c>scopeId</c> rows. The counts are the live ones, the points their centroids' mean.
/// Any other tier draws the features themselves, simplified first (Douglas–Peucker, <c>ST_Simplify</c> keeping collapsed
/// geometries, one tile unit at the tile's zoom — <c>ST_AsMVTGeom</c> then snaps them to the tile grid and repairs an
/// invalid polygon), each geometry computed once (XD01-457).</para>
///
/// <para><b>Properties.</b> A feature carries <c>id</c> (its id — the MVT feature id is numeric, so a map client
/// promotes this property instead), <c>name</c>, <c>assetTypeId</c>, <c>layerId</c> (its style override, when set),
/// the custom attributes its type's layer rules read (what <see cref="LayerResolver"/> evaluates, so a vector style
/// can resolve the same layer) and those the request asks for (<see cref="TileRequest.Properties"/>, XD01-512: what a
/// Project's labels and classifications read — one text[] parameter merged with the rules' keys in the SQL; none = the
/// same tile as without) except one named like those four. An aggregate point carries <c>assetTypeId</c> and
/// <c>count</c>.</para>
///
/// <para><b>Budget.</b> A tile holds at most <see cref="Budget"/>'s <see cref="TileFeatureBudget.ForLayer"/> discrete
/// features of each layer — the first by ordinal id (<c>COLLATE "C"</c>), as every other bounded read of this provider
/// orders them — and at most its <see cref="TileFeatureBudget.MaxFeaturesPerTile"/> in all: the first of those by layer,
/// then ordinal id (XD01-457).</para>
///
/// <para><b>Scope.</b> Like <see cref="PostgresAssetRenderQuery"/>: the read runs in a transaction stamped by
/// <see cref="TenantTransactionInterceptor"/> for the Row-Level Security policy, on a context built for the request's
/// <see cref="ITenantContext"/>, and the SQL itself keeps the caller's organization's rows and the shared
/// (<see cref="Guid.Empty"/>) ones — the shared ones alone without an organization — plus what the request's
/// <see cref="IFeatureReadGrants"/> adds (XD01-497): a granted organization's rows, or only those whose indexed
/// <c>scopeId</c> (<c>geo_entity_attribute</c>) is one of its grant's scopes, in the same statement. Never another
/// organization's beyond those.</para>
///
/// <para><b>Cancellation.</b> A request already cancelled throws <see cref="OperationCanceledException"/> before
/// touching the database — never an empty tile, which a cache would keep. A started read is not handed the token (an
/// abort mid-handshake can spoil a pooled connection, see <see cref="PostgresAssetRenderQuery"/>); it runs under its
/// own <see cref="QueryTimeout"/>.</para>
/// </summary>
public sealed class PostgresVectorTileSource : IVectorTileSource
{
    /// <summary>The tile's extent, in MVT units per side.</summary>
    public const int Extent = 4096;

    /// <summary>How far, in MVT units, a geometry is kept past the tile's edge (so lines and symbols meet across tiles).</summary>
    public const int Buffer = 64;

    /// <summary>The cells per side of an aggregate layer's grid.</summary>
    public const int AggregateGridSize = 64;

    /// <summary>
    /// The highest zoom whose aggregates are read from the cell rollup (levels <see cref="AggregateGridLevels"/> to
    /// <c>CellRollupMaxZoom + AggregateGridLevels</c>, as the <c>AddGeoEntityTileCells</c> migration keeps them); above it
    /// a tile is small enough to count its features live.
    /// </summary>
    public const int CellRollupMaxZoom = 12;

    /// <summary>How many levels an aggregate's cells are below its tile's zoom: <see cref="AggregateGridSize"/> = 2⁶.</summary>
    public const int AggregateGridLevels = 6;

    /// <summary>The default <see cref="MaxFeaturesPerTile"/>.</summary>
    public const int DefaultMaxFeaturesPerTile = TileFeatureBudget.DefaultMaxFeaturesPerTile;

    /// <summary>The longest a tile query may run.</summary>
    public static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The properties every discrete feature carries: a custom attribute of the same name is not added.</summary>
    private static readonly string[] ReservedProperties = [.. TileRequestedProperties.Reserved];

    private static readonly ILodPolicy VectorEverywhere = new LodPolicy(LodThresholds.VectorOnly);

    /// <summary>The statement up to the aggregate tier's cells: the tile, hidden layers, rule keys and discrete features.</summary>
    private const string TileSqlHead = """
        WITH tile AS (
            SELECT t.envelope, ST_XMin(t.envelope) AS xmin, ST_YMin(t.envelope) AS ymin,
                   ST_XMax(t.envelope) AS xmax, ST_YMax(t.envelope) AS ymax,
                   ST_TileEnvelope(@z, @x, @y, margin => @margin) AS clip
            FROM (SELECT ST_TileEnvelope(@z, @x, @y) AS envelope) AS t
        ),
        hidden AS (
            SELECT coalesce(array_agg(t."Id"::text), '{}') AS layers
            FROM asset_type t
            WHERE t."Id"::text = ANY(@layers) AND (t."MinZoom" > @z OR t."MaxZoom" < @z)
        ),
        rule_keys AS (
            SELECT r."AssetTypeId"::text AS layer, array_agg(DISTINCT c."Attribute") AS keys
            FROM layer_rule r
            JOIN layer_rule_condition c ON c."LayerRuleId" = r."Id"
            WHERE r."AssetTypeId"::text = ANY(@discrete)
            GROUP BY r."AssetTypeId"
        ),
        discrete AS (
            SELECT c.ord, c.layer, c."Id", c."Name", c."LayerId", c.custom_attributes, c.geom_3857
            FROM (
                SELECT array_position(@layers, e."AssetTypeId") AS ord, e."AssetTypeId" AS layer,
                       e."Id", e."Name", e."LayerId", e.custom_attributes, e.geom_3857,
                       row_number() OVER (PARTITION BY e."AssetTypeId" ORDER BY e."Id" COLLATE "C") AS rank
                FROM geo_entity e
                CROSS JOIN tile
                CROSS JOIN hidden
                WHERE e."AssetTypeId" = ANY(@discrete)
                  AND e."AssetTypeId" <> ALL(hidden.layers)
                  AND (e."OrganizationId" = ANY(@organizations) OR (e."OrganizationId" = ANY(@scopedOrganizations) AND EXISTS (
                      SELECT 1 FROM geo_entity_attribute a
                      JOIN unnest(@scopedOrganizations, @scopes) AS g(organization, scope) ON g.scope = a."Value"
                      WHERE a."EntityId" = e."Id" AND a."Key" = 'scopeId' AND g.organization = e."OrganizationId")))
                  AND e.geom_3857 && tile.clip
            ) AS c
            WHERE c.rank <= (@layerBudgets)[array_position(@discrete, c.layer)]
            ORDER BY c.ord, c."Id" COLLATE "C"
            LIMIT @budget
        ),
        discrete_features AS MATERIALIZED (
            SELECT d.ord, d.layer, d."Id" AS id, d."Name" AS name, d.layer AS "assetTypeId", d."LayerId"::text AS "layerId",
                   (SELECT jsonb_object_agg(k.key, d.custom_attributes ->> k.key)
                    FROM unnest(coalesce(rk.keys::text[], '{}') || @props) AS k(key)
                    WHERE d.custom_attributes ? k.key AND k.key <> ALL(@reserved)) AS attributes,
                   ST_AsMVTGeom(ST_Simplify(d.geom_3857, @tolerance, true), tile.envelope, @extent, @buffer, true) AS geom
            FROM discrete d
            CROSS JOIN tile
            LEFT JOIN rule_keys rk ON rk.layer = d.layer
        ),

        """;

    /// <summary>The statement after the aggregate tier's cells: their points, each layer's MVT and the tile.</summary>
    private const string TileSqlTail = """
        aggregate_features AS (
            SELECT a.ord, a.layer, a.layer AS "assetTypeId", a.count,
                   ST_AsMVTGeom(ST_SetSRID(ST_MakePoint(a.x, a.y), 3857), tile.envelope, @extent, @buffer, true) AS geom
            FROM aggregate_cells a
            CROSS JOIN tile
        ),
        layers AS (
            SELECT f.ord, ST_AsMVT(p, f.layer, @extent, 'geom' ORDER BY f.id COLLATE "C") AS mvt
            FROM discrete_features f
            CROSS JOIN LATERAL (SELECT f.id, f.name, f."assetTypeId", f."layerId", f.attributes, f.geom) AS p
            WHERE f.geom IS NOT NULL
            GROUP BY f.ord, f.layer
            UNION ALL
            SELECT f.ord, ST_AsMVT(p, f.layer, @extent, 'geom') AS mvt
            FROM aggregate_features f
            CROSS JOIN LATERAL (SELECT f."assetTypeId", f.count, f.geom) AS p
            WHERE f.geom IS NOT NULL
            GROUP BY f.ord, f.layer
        )
        SELECT string_agg(mvt, ''::bytea ORDER BY ord) FROM layers
        """;

    /// <summary>The aggregate tier counted from <c>geo_entity</c>, above <see cref="CellRollupMaxZoom"/>.</summary>
    private const string LiveAggregateCells = """
        aggregate_cells AS (
            SELECT array_position(@layers, e."AssetTypeId") AS ord, e."AssetTypeId" AS layer, count(*)::int AS count,
                   avg(ST_X(e.geom_3857_centroid)) AS x, avg(ST_Y(e.geom_3857_centroid)) AS y
            FROM geo_entity e
            CROSS JOIN tile
            CROSS JOIN hidden
            WHERE e."AssetTypeId" = ANY(@aggregate)
              AND e."AssetTypeId" <> ALL(hidden.layers)
              AND (e."OrganizationId" = ANY(@organizations) OR (e."OrganizationId" = ANY(@scopedOrganizations) AND EXISTS (
                  SELECT 1 FROM geo_entity_attribute a
                  JOIN unnest(@scopedOrganizations, @scopes) AS g(organization, scope) ON g.scope = a."Value"
                  WHERE a."EntityId" = e."Id" AND a."Key" = 'scopeId' AND g.organization = e."OrganizationId")))
              AND e.geom_3857_centroid && tile.envelope
              AND ST_X(e.geom_3857_centroid) >= tile.xmin AND ST_X(e.geom_3857_centroid) < tile.xmax
              AND ST_Y(e.geom_3857_centroid) >= tile.ymin AND ST_Y(e.geom_3857_centroid) < tile.ymax
            GROUP BY e."AssetTypeId", floor((ST_X(e.geom_3857_centroid) - tile.xmin) / @cell), floor((ST_Y(e.geom_3857_centroid) - tile.ymin) / @cell)
        ),
        """;

    /// <summary>
    /// The aggregate tier read from the cell rollup, up to <see cref="CellRollupMaxZoom"/>: the tile's folded cells and
    /// its pending changes, each grouped into the zoom + 6 grid by <c>geo_entity_tile_cell_index</c>, then
    /// <see cref="ScopedAggregateCells"/> when the read has a scope-limited grant, then <see cref="RollupAggregateCellsTail"/>.
    /// </summary>
    private const string RollupAggregateCells = """
        aggregate_cells AS (
            SELECT array_position(@layers, s.layer) AS ord, s.layer, sum(s.count)::int AS count,
                   sum(s.sx) / sum(s.count) AS x, sum(s.sy) / sum(s.count) AS y
            FROM (
                SELECT c."AssetTypeId" AS layer, c."X" AS cx, c."Y" AS cy, c."Count" AS count, c."SumX" AS sx, c."SumY" AS sy
                FROM geo_entity_tile_cell c
                WHERE c."OrganizationId" = ANY(@organizations) AND c."AssetTypeId" = ANY(@aggregate)
                  AND c."Level" = @level AND c."TileX" = @x AND c."TileY" = @southY
                UNION ALL
                SELECT d."AssetTypeId", geo_entity_tile_cell_index(d."X", @level), geo_entity_tile_cell_index(d."Y", @level),
                       d."Count", d."X" * d."Count", d."Y" * d."Count"
                FROM geo_entity_tile_cell_change d
                CROSS JOIN tile
                WHERE d."OrganizationId" = ANY(@organizations) AND d."AssetTypeId" = ANY(@aggregate)
                  AND d."X" BETWEEN tile.xmin AND tile.xmax
                  AND geo_entity_tile_cell_index(d."X", @z) = @x AND geo_entity_tile_cell_index(d."Y", @z) = @southY

        """;

    /// <summary>The end of <see cref="RollupAggregateCells"/>: the cells grouped per layer and cell.</summary>
    private const string RollupAggregateCellsTail = """
            ) AS s
            CROSS JOIN hidden
            WHERE s.layer <> ALL(hidden.layers)
            GROUP BY s.layer, s.cx, s.cy
            HAVING sum(s.count) > 0
        ),
        """;

    /// <summary>
    /// A scope-limited grant's features in the tile, for <see cref="RollupAggregateCells"/>: found from their indexed
    /// <c>scopeId</c> rows (each (organization, scope) pair once; never an organization the read covers whole, whose
    /// rows the cells already count) and placed in the same grid.
    /// </summary>
    private const string ScopedAggregateCells = """
        UNION ALL
                SELECT e."AssetTypeId", geo_entity_tile_cell_index(ST_X(e.geom_3857_centroid), @level),
                       geo_entity_tile_cell_index(ST_Y(e.geom_3857_centroid), @level),
                       1, ST_X(e.geom_3857_centroid), ST_Y(e.geom_3857_centroid)
                FROM (SELECT DISTINCT g.organization, g.scope FROM unnest(@scopedOrganizations, @scopes) AS g(organization, scope)) AS g
                JOIN geo_entity_attribute a ON a."Key" = 'scopeId' AND a."Value" = g.scope
                JOIN geo_entity e ON e."Id" = a."EntityId" AND e."OrganizationId" = g.organization
                WHERE e."OrganizationId" <> ALL(@organizations) AND e."AssetTypeId" = ANY(@aggregate)
                  AND e.geom_3857_centroid IS NOT NULL AND NOT ST_IsEmpty(e.geom_3857_centroid)
                  AND geo_entity_tile_cell_index(ST_X(e.geom_3857_centroid), @z) = @x
                  AND geo_entity_tile_cell_index(ST_Y(e.geom_3857_centroid), @z) = @southY
        """;

    private const string LiveTileSql = TileSqlHead + LiveAggregateCells + TileSqlTail;

    private const string RollupTileSql = TileSqlHead + RollupAggregateCells + RollupAggregateCellsTail + TileSqlTail;

    private const string ScopedRollupTileSql = TileSqlHead + RollupAggregateCells + ScopedAggregateCells + RollupAggregateCellsTail + TileSqlTail;

    private readonly DbContextOptions<GeoAssetsDbContext> _dbOptions;
    private readonly ITenantContext _tenantContext;
    private readonly ILodPolicy _lodPolicy;
    private readonly TimeProvider _timeProvider;
    private readonly IFeatureReadGrants? _readGrants;

    /// <param name="dbOptions">Options for the per-tile contexts. Must not enable a retrying execution strategy: each read runs in an explicit transaction.</param>
    /// <param name="tenantContext">The request's tenant; <c>null</c> = none (the shared features only).</param>
    /// <param name="lodPolicy">Which tier each layer is drawn as; <c>null</c> = every layer as vector features at every zoom.</param>
    /// <param name="timeProvider">The query timeout's clock.</param>
    /// <param name="budget">The tile's discrete-feature budget (<see cref="Budget"/>); <c>null</c> = <see cref="TileFeatureBudget.Default"/>.</param>
    /// <param name="readGrants">What the request may read of other organizations (XD01-497); <c>null</c> = nothing.</param>
    public PostgresVectorTileSource(
        DbContextOptions<GeoAssetsDbContext> dbOptions,
        ITenantContext? tenantContext,
        ILodPolicy? lodPolicy,
        TimeProvider timeProvider,
        TileFeatureBudget? budget = null,
        IFeatureReadGrants? readGrants = null)
    {
        ArgumentNullException.ThrowIfNull(dbOptions);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _tenantContext = tenantContext ?? NullTenantContext.Instance;
        _dbOptions = new DbContextOptionsBuilder<GeoAssetsDbContext>(dbOptions)
            .AddInterceptors(new TenantTransactionInterceptor(_tenantContext))
            .Options;
        _lodPolicy = lodPolicy ?? VectorEverywhere;
        _timeProvider = timeProvider;
        Budget = budget ?? TileFeatureBudget.Default;
        _readGrants = readGrants;
    }

    /// <summary>How many discrete features one tile holds, in all and per layer.</summary>
    public TileFeatureBudget Budget { get; }

    /// <summary>The most discrete features one tile holds.</summary>
    public int MaxFeaturesPerTile => Budget.MaxFeaturesPerTile;

    public async Task<TilePayload> GetVectorTileAsync(TileRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        var address = request.Address;
        var layers = new List<string>();
        var discrete = new List<string>();
        var aggregate = new List<string>();
        foreach (var layerId in request.LayerSet.LayerIds)
        {
            var tier = _lodPolicy.Decide(layerId, address.Z);
            if (tier == TileRenderTier.Hidden) continue;

            layers.Add(layerId);
            (tier == TileRenderTier.Aggregate ? aggregate : discrete).Add(layerId);
        }

        if (layers.Count == 0) return TilePayload.Empty(TileFormats.MapboxVectorTileContentType);

        IReadOnlyList<FeatureReadGrant> grants = _readGrants is null ? [] : await _readGrants.GetAsync(ct).ConfigureAwait(false);
        var scope = FeatureReadScope.Of(_tenantContext.CurrentOrganizationId, grants);
        ct.ThrowIfCancellationRequested();

        var content = await ReadTileAsync(address, scope, layers, discrete, aggregate, request.Properties).ConfigureAwait(false);
        return content is { Length: > 0 }
            ? new TilePayload(content, TileFormats.MapboxVectorTileContentType)
            : TilePayload.Empty(TileFormats.MapboxVectorTileContentType);
    }

    private async Task<byte[]?> ReadTileAsync(
        TileAddress address, FeatureReadScope scope, List<string> layers, List<string> discrete, List<string> aggregate, IReadOnlyList<string> properties)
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
                var connection = (NpgsqlConnection)db.Database.GetDbConnection();
                var npgsqlTransaction = (NpgsqlTransaction)transaction.GetDbTransaction();
                await scope.StampAsync(connection, npgsqlTransaction, timeout.Token).ConfigureAwait(false);

                // Up to CellRollupMaxZoom the aggregates come from the cell rollup, with a scope-limited grant's features added.
                var sql = address.Z > CellRollupMaxZoom ? LiveTileSql
                    : scope.Scopes.Length > 0 ? ScopedRollupTileSql
                    : RollupTileSql;
                var command = new NpgsqlCommand(sql, connection, npgsqlTransaction);
                await using (command.ConfigureAwait(false))
                {
                    AddParameters(command, address, scope, layers, discrete, aggregate, properties);
                    var result = await command.ExecuteScalarAsync(timeout.Token).ConfigureAwait(false);
                    await transaction.CommitAsync(timeout.Token).ConfigureAwait(false);
                    return result as byte[];
                }
            }
        }
    }

    private void AddParameters(
        NpgsqlCommand command, TileAddress address, FeatureReadScope scope, List<string> layers, List<string> discrete, List<string> aggregate,
        IReadOnlyList<string> properties)
    {
        var tileWidth = address.Envelope3857.Width;

        var parameters = command.Parameters;
        parameters.Add(new NpgsqlParameter("z", NpgsqlDbType.Integer) { Value = address.Z });
        parameters.Add(new NpgsqlParameter("x", NpgsqlDbType.Integer) { Value = address.X });
        parameters.Add(new NpgsqlParameter("y", NpgsqlDbType.Integer) { Value = address.Y });
        parameters.Add(new NpgsqlParameter("level", NpgsqlDbType.Integer) { Value = address.Z + AggregateGridLevels });
        parameters.Add(new NpgsqlParameter("southY", NpgsqlDbType.Integer) { Value = TileAddress.TilesPerAxis(address.Z) - 1 - address.Y });
        parameters.Add(new NpgsqlParameter("margin", NpgsqlDbType.Double) { Value = (double)Buffer / Extent });
        parameters.Add(new NpgsqlParameter("extent", NpgsqlDbType.Integer) { Value = Extent });
        parameters.Add(new NpgsqlParameter("buffer", NpgsqlDbType.Integer) { Value = Buffer });
        parameters.Add(new NpgsqlParameter("tolerance", NpgsqlDbType.Double) { Value = tileWidth / Extent });
        parameters.Add(new NpgsqlParameter("cell", NpgsqlDbType.Double) { Value = tileWidth / AggregateGridSize });
        parameters.Add(new NpgsqlParameter("budget", NpgsqlDbType.Integer) { Value = MaxFeaturesPerTile });
        parameters.Add(new NpgsqlParameter("organizations", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = scope.Organizations });
        parameters.Add(new NpgsqlParameter("scopedOrganizations", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = scope.ScopedOrganizations });
        parameters.Add(TextArray("scopes", scope.Scopes));
        parameters.Add(TextArray("layers", layers));
        parameters.Add(TextArray("discrete", discrete));
        parameters.Add(new NpgsqlParameter("layerBudgets", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = discrete.Select(Budget.ForLayer).ToArray() });
        parameters.Add(TextArray("aggregate", aggregate));
        parameters.Add(TextArray("reserved", ReservedProperties));
        parameters.Add(TextArray("props", properties));
    }

    private static NpgsqlParameter TextArray(string name, IReadOnlyCollection<string> values) =>
        new(name, NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = values.ToArray() };
}
