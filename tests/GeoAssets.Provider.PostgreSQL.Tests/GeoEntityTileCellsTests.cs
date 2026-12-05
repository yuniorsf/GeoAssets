using System.Globalization;
using FluentAssertions;
using GeoAssets.Core.Rendering;
using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Provider.PostgreSQL.Repositories;
using GeoAssets.Provider.PostgreSQL.Tests.TestDoubles;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// The aggregate tiles' cell rollup (XD01-606) against real PostGIS: the <c>AddGeoEntityTileCells</c> migration's
/// triggers, backfill and down; <see cref="PostgresVectorTileSource"/>'s aggregates up to
/// <see cref="PostgresVectorTileSource.CellRollupMaxZoom"/>, which answer what counting <c>geo_entity</c> per tile
/// answered — changes pending or folded, after moves, deletes and edits; and <see cref="PostgresTileCellCompaction"/>.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class GeoEntityTileCellsTests(PostgresContainerFixture fixture)
{
    private const string PreviousMigration = "20261201174906_AddIconTint";

    /// <summary>The aggregate cells counted from <c>geo_entity</c>, as the tile source does above the rollup's zooms.</summary>
    private const string LiveCells = """
        WITH tile AS (
            SELECT t.envelope, ST_XMin(t.envelope) AS xmin, ST_YMin(t.envelope) AS ymin,
                   ST_XMax(t.envelope) AS xmax, ST_YMax(t.envelope) AS ymax
            FROM (SELECT ST_TileEnvelope(@z, @x, @y) AS envelope) AS t
        ),
        cells AS (
            SELECT count(*)::int AS count, avg(ST_X(e.geom_3857_centroid)) AS x, avg(ST_Y(e.geom_3857_centroid)) AS y
            FROM geo_entity e
            CROSS JOIN tile
            WHERE e."AssetTypeId" = @type AND e."OrganizationId" = ANY(@organizations)
              AND e.geom_3857_centroid && tile.envelope
              AND ST_X(e.geom_3857_centroid) >= tile.xmin AND ST_X(e.geom_3857_centroid) < tile.xmax
              AND ST_Y(e.geom_3857_centroid) >= tile.ymin AND ST_Y(e.geom_3857_centroid) < tile.ymax
            GROUP BY floor((ST_X(e.geom_3857_centroid) - tile.xmin) / @cell), floor((ST_Y(e.geom_3857_centroid) - tile.ymin) / @cell)
        )
        SELECT c.count, ST_X(g.geom)::int, ST_Y(g.geom)::int
        FROM cells c
        CROSS JOIN tile
        CROSS JOIN LATERAL (SELECT ST_AsMVTGeom(ST_SetSRID(ST_MakePoint(c.x, c.y), 3857), tile.envelope, 4096, 64, true) AS geom) AS g
        WHERE g.geom IS NOT NULL
        """;

    private static readonly int[] RollupZooms = [3, 7, 10, PostgresVectorTileSource.CellRollupMaxZoom];

    private static string NewId(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..30];

    private static async Task<NpgsqlConnection> OpenAsync(string connectionString)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task<object?> ScalarAsync(NpgsqlCommand command, params (string Name, object Value)[] parameters)
    {
        await using (command)
        {
            foreach (var (name, value) in parameters)
                command.Parameters.AddWithValue(name, value);
            return await command.ExecuteScalarAsync();
        }
    }

    /// <summary>Inserts a row of <paramref name="type"/> and <paramref name="organization"/> whose geometry is <paramref name="wkt"/> (SRID 4326; <c>null</c> = none).</summary>
    private static Task<object?> InsertAsync(NpgsqlConnection connection, string id, string? wkt, string type, Guid organization) =>
        ScalarAsync(new NpgsqlCommand("""
            INSERT INTO geo_entity ("Id", "Name", "AssetTypeId", "OrganizationId", geom, custom_attributes, topology)
            VALUES (@id, @id, @type, @organization, ST_GeomFromText(@wkt::text, 4326), '{}', '[]')
            """, connection),
            ("id", id),
            ("type", type),
            ("organization", organization),
            ("wkt", (object?)wkt ?? DBNull.Value));

    private static Task<object?> MoveAsync(NpgsqlConnection connection, string id, double lon, double lat) =>
        ScalarAsync(new NpgsqlCommand("""UPDATE geo_entity SET geom = ST_SetSRID(ST_MakePoint(@lon, @lat), 4326) WHERE "Id" = @id""", connection),
            ("id", id),
            ("lon", lon),
            ("lat", lat));

    private static Task<object?> DeleteAsync(NpgsqlConnection connection, params string[] ids) =>
        ScalarAsync(new NpgsqlCommand("""DELETE FROM geo_entity WHERE "Id" = ANY(@ids)""", connection), ("ids", ids));

    private static async Task<long> PendingAsync(NpgsqlConnection connection, string type) =>
        (long)(await ScalarAsync(new NpgsqlCommand("""SELECT count(*) FROM geo_entity_tile_cell_change WHERE "AssetTypeId" = @type""", connection), ("type", type)))!;

    private static string Point(double lon, double lat) => string.Create(CultureInfo.InvariantCulture, $"POINT({lon} {lat})");

    /// <summary>Folds every pending change.</summary>
    private async Task FoldAllAsync()
    {
        var compaction = new PostgresTileCellCompaction(fixture.ConnectionString);
        while (await compaction.CompactAsync(CancellationToken.None) > 0)
        {
        }
    }

    private static async Task<List<(long Count, int X, int Y)>> LiveAsync(NpgsqlConnection connection, TileAddress tile, string type, Guid organization)
    {
        var cells = new List<(long Count, int X, int Y)>();
        await using var command = new NpgsqlCommand(LiveCells, connection);
        command.Parameters.AddWithValue("z", tile.Z);
        command.Parameters.AddWithValue("x", tile.X);
        command.Parameters.AddWithValue("y", tile.Y);
        command.Parameters.AddWithValue("type", type);
        command.Parameters.AddWithValue("organizations", new[] { organization, Guid.Empty });
        command.Parameters.AddWithValue("cell", tile.Envelope3857.Width / PostgresVectorTileSource.AggregateGridSize);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            cells.Add((reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2)));
        return cells;
    }

    /// <summary>The aggregate cells of <paramref name="type"/> the source draws in <paramref name="tile"/> for <paramref name="organization"/>.</summary>
    private async Task<List<(long Count, int X, int Y)>> DrawnAsync(TileAddress tile, string type, Guid organization)
    {
        var policy = new LodPolicy(LodThresholds.VectorOnly, new Dictionary<string, LodThresholds>(StringComparer.Ordinal) { [type] = new(20, 20) });
        var source = new PostgresVectorTileSource(fixture.CreateOptions(), new FakeTenantContext(organization), policy, TimeProvider.System);
        var payload = await source.GetVectorTileAsync(new TileRequest(new TileLayerSet("test", [type]), tile), CancellationToken.None);
        return payload.IsEmpty
            ? []
            : [.. MvtTile.Decode(payload.Content)[type].Features
                .Select(f => (Convert.ToInt64(f.Properties["count"], CultureInfo.InvariantCulture), f.Parts[0][0].X, f.Parts[0][0].Y))];
    }

    private static long Total(IEnumerable<(long Count, int X, int Y)> cells) => cells.Sum(c => c.Count);

    // ── Aggregates read from the rollup ───────────────────────────────────────

    [Fact]
    public async Task AnAggregateTile_CountsAndPlacesItsCellsAsCountingGeoEntityDoes_AtEveryRollupZoom_PendingOrFolded()
    {
        var type = Guid.NewGuid().ToString("D");
        var organization = Guid.NewGuid();
        var other = Guid.NewGuid();
        var tile12 = TileAddress.Containing(-46.6, -23.5, PostgresVectorTileSource.CellRollupMaxZoom);
        var box = tile12.Envelope4326;
        string At(double fx, double fy) => string.Create(
            CultureInfo.InvariantCulture, $"{box.MinLon + (fx * (box.MaxLon - box.MinLon))} {box.MinLat + (fy * (box.MaxLat - box.MinLat))}");

        var ids = new List<string>();
        await using var connection = await OpenAsync(fixture.ConnectionString);
        try
        {
            for (var i = 0; i < 30; i++)
            {
                var (fx, fy) = (0.05 + (0.006 * (i % 6)), 0.05 + (0.007 * (i / 6)));
                var id = NewId("sq");
                ids.Add(id);
                await InsertAsync(connection, id, $"POLYGON(({At(fx, fy)}, {At(fx + 0.004, fy)}, {At(fx + 0.004, fy + 0.004)}, {At(fx, fy + 0.004)}, {At(fx, fy)}))", type, organization);
            }

            (string Prefix, string? Wkt, Guid Organization)[] others =
            [
                ("line", $"LINESTRING({At(0.3, 0.6)}, {At(0.35, 0.7)}, {At(0.42, 0.66)})", organization),
                ("shared", $"POINT({At(0.9, 0.2)})", Guid.Empty),
                ("edge", $"POLYGON(({At(0.95, 0.4)}, {At(1.3, 0.4)}, {At(1.3, 0.45)}, {At(0.95, 0.45)}, {At(0.95, 0.4)}))", organization),
                ("other", $"POINT({At(0.5, 0.5)})", other),
                ("none", null, organization),
                ("north", "POINT(10 89.9)", organization),
            ];
            foreach (var (prefix, wkt, owner) in others)
            {
                var id = NewId(prefix);
                ids.Add(id);
                await InsertAsync(connection, id, wkt, type, owner);
            }

            (await PendingAsync(connection, type)).Should().Be(34, "every row with a centroid, the one beyond Web Mercator excepted");
            foreach (var zoom in RollupZooms)
            {
                var tile = TileAddress.Containing(-46.6, -23.5, zoom);
                var expected = await LiveAsync(connection, tile, type, organization);
                (await DrawnAsync(tile, type, organization)).Should().BeEquivalentTo(expected, $"pending, at zoom {zoom}");
            }

            await FoldAllAsync();

            (await PendingAsync(connection, type)).Should().Be(0);
            var live12 = await LiveAsync(connection, tile12, type, organization);
            Total(live12).Should().Be(32, "the 30 squares, the line and the shared point — not the straddling one, another organization's or the empty ones");
            live12.Should().Contain(c => c.Count > 1, "several squares share a cell");
            foreach (var zoom in RollupZooms)
            {
                var tile = TileAddress.Containing(-46.6, -23.5, zoom);
                (await DrawnAsync(tile, type, organization)).Should().BeEquivalentTo(await LiveAsync(connection, tile, type, organization), $"folded, at zoom {zoom}");
            }
        }
        finally
        {
            await DeleteAsync(connection, [.. ids]);
            await FoldAllAsync();
        }
    }

    [Fact]
    public async Task MovesDeletesAndEdits_AreFollowed_PendingOrFolded()
    {
        var type = Guid.NewGuid().ToString("D");
        var organization = Guid.NewGuid();
        var here = TileAddress.Containing(-38.5, -12.9, 10);
        var there = TileAddress.Containing(-40.5, -14.9, 10);
        var a = NewId("a");
        var b = NewId("b");
        await using var connection = await OpenAsync(fixture.ConnectionString);
        try
        {
            await InsertAsync(connection, a, Point(-38.5, -12.9), type, organization);
            await InsertAsync(connection, b, Point(-38.5, -12.9), type, organization);
            await FoldAllAsync();
            (await DrawnAsync(here, type, organization)).Should().ContainSingle().Which.Count.Should().Be(2);

            await MoveAsync(connection, b, -40.5, -14.9);

            (await DrawnAsync(here, type, organization)).Should().ContainSingle().Which.Count.Should().Be(1, "pending: b moved away");
            (await DrawnAsync(there, type, organization)).Should().ContainSingle().Which.Count.Should().Be(1, "pending: b moved here");
            await FoldAllAsync();
            (await DrawnAsync(here, type, organization)).Should().ContainSingle().Which.Count.Should().Be(1, "folded");
            (await DrawnAsync(there, type, organization)).Should().ContainSingle().Which.Count.Should().Be(1, "folded");

            await ScalarAsync(new NpgsqlCommand("""UPDATE geo_entity SET "Name" = 'renamed', custom_attributes = '{"k":"v"}' WHERE "Id" = @id""", connection), ("id", a));
            (await PendingAsync(connection, type)).Should().Be(0, "an edit that keeps the organization, type and centroid changes no cell");

            await DeleteAsync(connection, a);

            (await DrawnAsync(here, type, organization)).Should().BeEmpty("pending: a was deleted");
            await FoldAllAsync();
            (await DrawnAsync(here, type, organization)).Should().BeEmpty("folded");
            (await ScalarAsync(new NpgsqlCommand("""SELECT count(*) FROM geo_entity_tile_cell WHERE "AssetTypeId" = @type AND "Count" <> 0 AND ("SumX" = 0) <> ("Count" = 0)""", connection),
                ("type", type))).Should().Be(0L, "an emptied cell's sums are reset with its count");
        }
        finally
        {
            await DeleteAsync(connection, a, b);
            await FoldAllAsync();
        }
    }

    // ── Compaction ────────────────────────────────────────────────────────────

    [Fact]
    public async Task WhileAnotherReplicaCompacts_ACompactionFoldsNothing()
    {
        var type = Guid.NewGuid().ToString("D");
        var id = NewId("p");
        await using var connection = await OpenAsync(fixture.ConnectionString);
        try
        {
            await InsertAsync(connection, id, Point(-38.5, -12.9), type, Guid.NewGuid());
            var compaction = new PostgresTileCellCompaction(fixture.ConnectionString);

            await using (var replica = await OpenAsync(fixture.ConnectionString))
            await using (var transaction = await replica.BeginTransactionAsync())
            {
                await using (var lockCommand = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtext('geoassets.geo_entity_tile_cell'))", replica, transaction))
                    await lockCommand.ExecuteNonQueryAsync();

                (await compaction.CompactAsync(CancellationToken.None)).Should().Be(0);
                (await PendingAsync(connection, type)).Should().Be(1);
            }

            (await compaction.CompactAsync(CancellationToken.None)).Should().BePositive();
            await FoldAllAsync();
            (await PendingAsync(connection, type)).Should().Be(0);
        }
        finally
        {
            await DeleteAsync(connection, id);
            await FoldAllAsync();
        }
    }

    [Fact]
    public async Task ACompaction_FoldsAtMostItsBatch()
    {
        var type = Guid.NewGuid().ToString("D");
        var ids = new[] { NewId("p"), NewId("p"), NewId("p") };
        await using var connection = await OpenAsync(fixture.ConnectionString);
        try
        {
            foreach (var id in ids)
                await InsertAsync(connection, id, Point(-38.5, -12.9), type, Guid.NewGuid());

            (await new PostgresTileCellCompaction(fixture.ConnectionString, batchSize: 2).CompactAsync(CancellationToken.None)).Should().Be(2);
        }
        finally
        {
            await DeleteAsync(connection, ids);
            await FoldAllAsync();
        }
    }

    [Fact]
    public void TheCompaction_RequiresAConnectionString_AndAPositiveBatch()
    {
        FluentActions.Invoking(() => new PostgresTileCellCompaction(" ")).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => new PostgresTileCellCompaction(fixture.ConnectionString, batchSize: 0)).Should().Throw<ArgumentOutOfRangeException>();
        new PostgresTileCellCompaction(fixture.ConnectionString).BatchSize.Should().Be(PostgresTileCellCompaction.DefaultBatchSize);
        PostgresTileCellCompaction.MinLevel.Should().Be(6);
        PostgresTileCellCompaction.MaxLevel.Should().Be(18, "the levels the AddGeoEntityTileCells migration backfills");
    }

    [Fact]
    public void AddPostgresTileCellCompaction_RegistersTheCompactionOnce()
    {
        var services = new ServiceCollection();

        services.AddPostgresTileCellCompaction(fixture.ConnectionString);
        services.AddPostgresTileCellCompaction("Host=elsewhere");

        services.Should().ContainSingle(d => d.ServiceType == typeof(ITileCellCompaction))
            .Which.Lifetime.Should().Be(ServiceLifetime.Singleton);
    }

    // ── The migration ─────────────────────────────────────────────────────────

    [Fact]
    public async Task OnADatabaseWithRows_BackfillsEveryLevel_CapturesWrites_FollowsATruncate_AndDownDropsIt()
    {
        var database = $"xd606_{Guid.NewGuid():N}";
        await AdministerAsync("CREATE DATABASE " + database);

        var connectionString = new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Database = database, Pooling = false }.ConnectionString;
        try
        {
            var options = new DbContextOptionsBuilder<GeoAssetsDbContext>()
                .UseNpgsql(connectionString, npgsql => npgsql.UseNetTopologySuite())
                .Options;
            await using var db = new GeoAssetsDbContext(options);
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(PreviousMigration);

            var organization = Guid.NewGuid();
            await using (var before = await OpenAsync(connectionString))
            {
                await InsertAsync(before, "a", Point(-38.5, -12.9), "poles", organization);
                await InsertAsync(before, "b", Point(-38.5001, -12.9001), "poles", organization);
                await InsertAsync(before, "c", "LINESTRING(-38.5 -12.9, -38.4 -12.8)", "lines", Guid.Empty);
                await InsertAsync(before, "none", null, "poles", organization);
            }

            await migrator.MigrateAsync();

            await using (var after = await OpenAsync(connectionString))
            {
                (await ScalarAsync(new NpgsqlCommand("""SELECT count(DISTINCT "Level") FROM geo_entity_tile_cell""", after))).Should().Be(13L);
                (await ScalarAsync(new NpgsqlCommand("""SELECT min("Level")::int * 100 + max("Level")::int FROM geo_entity_tile_cell""", after))).Should().Be(618);
                (await ScalarAsync(new NpgsqlCommand("""SELECT count(*) FROM (SELECT "Level" FROM geo_entity_tile_cell GROUP BY "Level" HAVING sum("Count") <> 3) s""", after))).Should().Be(0L,
                    "each level counts the three rows with a centroid once");
                (await ScalarAsync(new NpgsqlCommand("""SELECT "Count" FROM geo_entity_tile_cell WHERE "Level" = 6 AND "AssetTypeId" = 'poles'""", after))).Should().Be(2L);
                (await ScalarAsync(new NpgsqlCommand("""SELECT bool_and("TileX" = "X" >> 6 AND "TileY" = "Y" >> 6) FROM geo_entity_tile_cell""", after))).Should().Be(true);
                (await ScalarAsync(new NpgsqlCommand("SELECT count(*) FROM geo_entity_tile_cell_change", after))).Should().Be(0L, "backfilled, not captured");

                // A role that may write geo_entity only — under its Row-Level Security — still has its write captured.
                await using (var grant = new NpgsqlCommand(
                    """
                    DO $$ BEGIN
                        IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'xd606_geo_entity_writer') THEN
                            CREATE ROLE xd606_geo_entity_writer NOLOGIN;
                        END IF;
                    END $$;
                    GRANT SELECT, INSERT ON geo_entity TO xd606_geo_entity_writer;
                    SET ROLE xd606_geo_entity_writer
                    """,
                    after))
                    await grant.ExecuteNonQueryAsync();
                try
                {
                    await ScalarAsync(new NpgsqlCommand("SELECT set_config('app.current_organization_id', @organization, false)", after), ("organization", organization.ToString()));
                    await InsertAsync(after, "d", Point(-38.5, -12.9), "poles", organization);
                }
                finally
                {
                    await using var reset = new NpgsqlCommand("RESET ROLE; DROP OWNED BY xd606_geo_entity_writer; DROP ROLE xd606_geo_entity_writer", after);
                    await reset.ExecuteNonQueryAsync();
                }

                (await ScalarAsync(new NpgsqlCommand("SELECT count(*) FROM geo_entity_tile_cell_change", after))).Should().Be(1L);

                await ScalarAsync(new NpgsqlCommand("TRUNCATE geo_entity CASCADE", after));
                (await ScalarAsync(new NpgsqlCommand("SELECT (SELECT count(*) FROM geo_entity_tile_cell) + (SELECT count(*) FROM geo_entity_tile_cell_change)", after))).Should().Be(0L);
            }

            await migrator.MigrateAsync(PreviousMigration);

            await using (var down = await OpenAsync(connectionString))
            {
                (await ScalarAsync(new NpgsqlCommand("""
                    SELECT (SELECT count(*) FROM pg_tables WHERE tablename LIKE 'geo_entity_tile_cell%')
                         + (SELECT count(*) FROM pg_trigger WHERE tgname LIKE 'geo_entity_tile_cell%')
                         + (SELECT count(*) FROM pg_proc WHERE proname LIKE 'geo_entity_tile_cell%')
                    """, down))).Should().Be(0L);
                await InsertAsync(down, "e", Point(-38.5, -12.9), "poles", organization);
            }
        }
        finally
        {
            await AdministerAsync("DROP DATABASE IF EXISTS " + database + " WITH (FORCE)");
        }
    }

    /// <summary>Runs <paramref name="sql"/> (no parameters: it names a database) on the collection's database.</summary>
    private async Task AdministerAsync(string sql)
    {
        await using var db = new GeoAssetsDbContext(fixture.CreateOptions());
        await db.Database.ExecuteSqlRawAsync(sql);
    }
}
