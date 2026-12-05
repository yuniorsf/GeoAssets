using Npgsql;
using NpgsqlTypes;

namespace GeoAssets.Provider.PostgreSQL.Repositories;

/// <summary>
/// The PostgreSQL <see cref="ITileCellCompaction"/> (XD01-606): moves the oldest rows of <c>geo_entity_tile_cell_change</c>
/// (each a centroid a committed write added or removed, captured by the <c>AddGeoEntityTileCells</c> migration's triggers)
/// into <c>geo_entity_tile_cell</c>, at every level the rollup keeps, in one statement — so a tile reading cells and
/// pending changes together never sees a change twice or not at all. Changes are folded in id order, cells upserted in
/// key order. A transaction-scoped advisory lock keeps one replica compacting at a time; the others answer 0.
///
/// <para>Runs as the connection string's role: the rollup's Row-Level Security is enabled, not forced, so its owner (the
/// role the hosts connect as) folds every organization's changes.</para>
/// </summary>
public sealed class PostgresTileCellCompaction : ITileCellCompaction
{
    /// <summary>The default <see cref="BatchSize"/>.</summary>
    public const int DefaultBatchSize = 50_000;

    /// <summary>The lowest level the rollup keeps: a zoom-0 tile's cells.</summary>
    public const int MinLevel = PostgresVectorTileSource.AggregateGridLevels;

    /// <summary>The highest level the rollup keeps: a <see cref="PostgresVectorTileSource.CellRollupMaxZoom"/> tile's cells.</summary>
    public const int MaxLevel = PostgresVectorTileSource.CellRollupMaxZoom + PostgresVectorTileSource.AggregateGridLevels;

    private const string CompactSql = """
        WITH locked AS (
            SELECT pg_try_advisory_xact_lock(hashtext('geoassets.geo_entity_tile_cell')) AS held
        ),
        batch AS (
            DELETE FROM geo_entity_tile_cell_change
            WHERE "Id" IN (
                SELECT c."Id" FROM geo_entity_tile_cell_change c, locked
                WHERE locked.held
                ORDER BY c."Id"
                LIMIT @batch)
            RETURNING "OrganizationId", "AssetTypeId", "X", "Y", "Count"
        ),
        folded AS (
            INSERT INTO geo_entity_tile_cell AS cell
                ("OrganizationId", "AssetTypeId", "Level", "TileX", "TileY", "X", "Y", "Count", "SumX", "SumY")
            SELECT s.organization, s.asset_type, s.level, s.x >> 6, s.y >> 6, s.x, s.y, sum(s.count), sum(s.sx), sum(s.sy)
            FROM (
                SELECT b."OrganizationId" AS organization, b."AssetTypeId" AS asset_type, l.level::smallint AS level,
                       geo_entity_tile_cell_index(b."X", l.level) AS x, geo_entity_tile_cell_index(b."Y", l.level) AS y,
                       b."Count" AS count, b."X" * b."Count" AS sx, b."Y" * b."Count" AS sy
                FROM batch b
                CROSS JOIN generate_series(@minLevel, @maxLevel) AS l(level)
            ) AS s
            GROUP BY s.organization, s.asset_type, s.level, s.x, s.y
            HAVING sum(s.count) <> 0 OR sum(s.sx) <> 0 OR sum(s.sy) <> 0
            ORDER BY s.organization, s.asset_type, s.level, s.x, s.y
            ON CONFLICT ON CONSTRAINT "PK_geo_entity_tile_cell" DO UPDATE SET
                "Count" = cell."Count" + EXCLUDED."Count",
                "SumX" = CASE WHEN cell."Count" + EXCLUDED."Count" = 0 THEN 0 ELSE cell."SumX" + EXCLUDED."SumX" END,
                "SumY" = CASE WHEN cell."Count" + EXCLUDED."Count" = 0 THEN 0 ELSE cell."SumY" + EXCLUDED."SumY" END
        )
        SELECT count(*)::int FROM batch
        """;

    private readonly string _connectionString;

    /// <param name="connectionString">The GeoAssets database's, migrated with <c>AddGeoEntityTileCells</c>.</param>
    /// <param name="batchSize">The most changes one compaction folds; <c>null</c> = <see cref="DefaultBatchSize"/>.</param>
    public PostgresTileCellCompaction(string connectionString, int? batchSize = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        if (batchSize is < 1) throw new ArgumentOutOfRangeException(nameof(batchSize), batchSize, "A batch folds at least one change.");

        _connectionString = connectionString;
        BatchSize = batchSize ?? DefaultBatchSize;
    }

    /// <inheritdoc />
    public int BatchSize { get; }

    /// <inheritdoc />
    public async Task<int> CompactAsync(CancellationToken ct)
    {
        var connection = new NpgsqlConnection(_connectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            var command = new NpgsqlCommand(CompactSql, connection);
            await using (command.ConfigureAwait(false))
            {
                command.Parameters.Add(new NpgsqlParameter("batch", NpgsqlDbType.Integer) { Value = BatchSize });
                command.Parameters.Add(new NpgsqlParameter("minLevel", NpgsqlDbType.Integer) { Value = MinLevel });
                command.Parameters.Add(new NpgsqlParameter("maxLevel", NpgsqlDbType.Integer) { Value = MaxLevel });
                return (int)(await command.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
            }
        }
    }
}
