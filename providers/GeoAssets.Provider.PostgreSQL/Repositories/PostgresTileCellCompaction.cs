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
/// <para>Any role may run it: the fold is a SECURITY DEFINER function owned by the rollup's owner, whose Row-Level Security
/// is enabled, not forced, so it folds every organization's changes even for a host connecting as a role that neither
/// owns the tables nor bypasses their policies (XD01-601), which would otherwise see and fold its own organization's
/// only.</para>
/// </summary>
public sealed class PostgresTileCellCompaction : ITileCellCompaction
{
    /// <summary>The default <see cref="BatchSize"/>.</summary>
    public const int DefaultBatchSize = 50_000;

    /// <summary>The lowest level the rollup keeps: a zoom-0 tile's cells.</summary>
    public const int MinLevel = PostgresVectorTileSource.AggregateGridLevels;

    /// <summary>The highest level the rollup keeps: a <see cref="PostgresVectorTileSource.CellRollupMaxZoom"/> tile's cells.</summary>
    public const int MaxLevel = PostgresVectorTileSource.CellRollupMaxZoom + PostgresVectorTileSource.AggregateGridLevels;

    /// <summary>
    /// The fold itself is the <c>AdmitSharedAndGrantedReadsUnderRowLevelSecurity</c> migration's
    /// <c>geo_entity_tile_cell_compact</c> (XD01-601): SECURITY DEFINER, so it runs as the tables' owner, whose row-level
    /// security policies don't apply.
    /// </summary>
    private const string CompactSql = "SELECT geo_entity_tile_cell_compact(@batch, @minLevel, @maxLevel)";

    private readonly string _connectionString;

    /// <param name="connectionString">The GeoAssets database's, migrated through <c>AdmitSharedAndGrantedReadsUnderRowLevelSecurity</c>.</param>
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
