using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Provider.PostgreSQL.Migrations;
using GeoAssets.Provider.PostgreSQL.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// XD01-509 — the <c>AddMarkerShapes</c> migration and the nullable <c>varchar(16)</c> <c>"MarkerShape"</c> columns of
/// <c>layer</c> and <c>asset_type</c> behind <see cref="Layer.MarkerShape"/>/<see cref="AssetType.MarkerShape"/>: each shape
/// (and none) is stored by its lower-case name and read back by a fresh provider, a name no shape has reads as a circle, the
/// seeded rows set none, and the migration adds and drops exactly the two columns.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class MarkerShapePersistenceTests(PostgresContainerFixture fixture)
{
    private const string ShapesMigration = "20261201162154_AddMarkerShapes";
    private const string PreviousMigration = "20261127122237_AddTileVersions";

    private sealed class ExposedMigration : AddMarkerShapes
    {
        public new void Up(MigrationBuilder migrationBuilder) => base.Up(migrationBuilder);
        public new void Down(MigrationBuilder migrationBuilder) => base.Down(migrationBuilder);
    }

    private static PostgresAssetProvider CreateSut(DbContextOptions<GeoAssetsDbContext> options) =>
        new(new GeoAssetsDbContext(options), options, NullLogger<PostgresAssetProvider>.Instance, TimeProvider.System);

    public static TheoryData<MarkerShape?> Shapes() =>
        [null, MarkerShape.Circle, MarkerShape.Square, MarkerShape.Triangle, MarkerShape.Diamond, MarkerShape.Star, MarkerShape.Cross, MarkerShape.Icon];

    [Theory]
    [MemberData(nameof(Shapes))]
    public async Task AddAssetType_ThenReadFromAFreshProvider_RoundTripsTheShape(MarkerShape? shape)
    {
        var assetType = new AssetType { Name = $"Shape {shape}", MarkerShape = shape, IconUrl = shape == MarkerShape.Icon ? "/icons/pole.svg" : string.Empty };
        try
        {
            await using (var writer = CreateSut(fixture.CreateOptions()))
                writer.AddAssetType(assetType);

            await using var reader = CreateSut(fixture.CreateOptions());
            var reloaded = reader.GetAssetTypes().Single(t => t.Id == assetType.Id);

            reloaded.MarkerShape.Should().Be(shape);
            reloaded.IconUrl.Should().Be(assetType.IconUrl);
            (await StoredAsync("asset_type", assetType.Id)).Should().Be(shape is { } s ? MarkerShapes.Name(s) : null);
        }
        finally
        {
            await using var cleanup = CreateSut(fixture.CreateOptions());
            cleanup.DeleteAssetType(assetType.Id);
        }
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public async Task AddLayer_ThenReadFromAFreshProvider_RoundTripsTheShape(MarkerShape? shape)
    {
        var layer = new Layer { Name = $"Shape layer {shape}", GeometryType = GeometryType.Point, MarkerShape = shape };
        try
        {
            await using (var writer = CreateSut(fixture.CreateOptions()))
                writer.AddLayer(layer);

            await using var reader = CreateSut(fixture.CreateOptions());
            reader.GetLayers().Single(l => l.Id == layer.Id).MarkerShape.Should().Be(shape);
            (await StoredAsync("layer", layer.Id)).Should().Be(shape is { } s ? MarkerShapes.Name(s) : null);
        }
        finally
        {
            await using var cleanup = CreateSut(fixture.CreateOptions());
            cleanup.DeleteLayer(layer.Id);
        }
    }

    [Theory]
    [InlineData("hexagon", MarkerShape.Circle)]
    [InlineData("", MarkerShape.Circle)]
    [InlineData("TRIANGLE", MarkerShape.Triangle)]
    [InlineData(" star ", MarkerShape.Star)]
    public async Task AStoredName_IsReadAsItsShape_ANameNoShapeHasAsACircle(string stored, MarkerShape expected)
    {
        var assetType = new AssetType { Name = $"Stored {stored}" };
        var layer = new Layer { Name = $"Stored layer {stored}", GeometryType = GeometryType.Point };
        try
        {
            await using (var writer = CreateSut(fixture.CreateOptions()))
            {
                writer.AddAssetType(assetType);
                writer.AddLayer(layer);
            }

            await SetStoredAsync("asset_type", assetType.Id, stored);
            await SetStoredAsync("layer", layer.Id, stored);

            await using var reader = CreateSut(fixture.CreateOptions());
            reader.GetAssetTypes().Single(t => t.Id == assetType.Id).MarkerShape.Should().Be(expected);
            reader.GetLayers().Single(l => l.Id == layer.Id).MarkerShape.Should().Be(expected);
        }
        finally
        {
            await using var cleanup = CreateSut(fixture.CreateOptions());
            cleanup.DeleteLayer(layer.Id);
            cleanup.DeleteAssetType(assetType.Id);
        }
    }

    [Fact]
    public async Task SeededAssetTypesAndLayers_SetNoShape()
    {
        await using var sut = CreateSut(fixture.CreateOptions());

        var seededTypes = sut.GetAssetTypes().Where(t => t.IsBuiltIn).ToList();

        seededTypes.Should().NotBeEmpty();
        seededTypes.Should().OnlyContain(t => t.MarkerShape == null);
        sut.GetLayers().Where(l => !l.Name.StartsWith("Shape", StringComparison.Ordinal) && !l.Name.StartsWith("Stored", StringComparison.Ordinal))
            .Should().OnlyContain(l => l.MarkerShape == null, "every existing layer keeps drawing as before");
    }

    [Fact]
    public async Task Migration_AppliedByTheFixture_AddedTwoNullableVarchar16Columns()
    {
        await using var db = new GeoAssetsDbContext(fixture.CreateOptions());

        (await db.Database.GetAppliedMigrationsAsync()).Should().Contain(ShapesMigration);
        (await ShapeColumnsAsync(db)).Should().Equal(
            "asset_type:character varying:16:YES:",
            "layer:character varying:16:YES:");
    }

    [Fact]
    public async Task Migration_DownDropsTheColumns_AndUpRestoresThem()
    {
        await using var db = new GeoAssetsDbContext(fixture.CreateOptions());
        var migrator = db.GetService<IMigrator>();

        try
        {
            await migrator.MigrateAsync(PreviousMigration);
            (await ShapeColumnsAsync(db)).Should().BeEmpty();
        }
        finally
        {
            // Back to the head of the chain: the collection shares one database.
            await migrator.MigrateAsync();
        }

        (await ShapeColumnsAsync(db)).Should().HaveCount(2);
    }

    [Fact]
    public void Migration_Up_OnlyAddsTheTwoColumns_AndDownOnlyDropsThem()
    {
        var up = new MigrationBuilder(activeProvider: null);
        var down = new MigrationBuilder(activeProvider: null);
        var migration = new ExposedMigration();

        migration.Up(up);
        migration.Down(down);

        up.Operations.Should().AllBeOfType<AddColumnOperation>();
        up.Operations.Cast<AddColumnOperation>()
            .Select(o => (o.Table, o.Name, o.ClrType, o.IsNullable, o.MaxLength, o.DefaultValue))
            .Should().BeEquivalentTo(new[]
            {
                ("layer", "MarkerShape", typeof(string), true, (int?)16, (object?)null),
                ("asset_type", "MarkerShape", typeof(string), true, (int?)16, (object?)null),
            });
        down.Operations.Should().AllBeOfType<DropColumnOperation>();
        down.Operations.Cast<DropColumnOperation>().Select(o => (o.Table, o.Name))
            .Should().BeEquivalentTo(new[] { ("layer", "MarkerShape"), ("asset_type", "MarkerShape") });
    }

    [Fact]
    public async Task TheModel_HasNoPendingChanges_ForTheShapeColumns()
    {
        await using var db = new GeoAssetsDbContext(fixture.CreateOptions());

        db.Database.HasPendingModelChanges().Should().BeFalse("the snapshot carries both MarkerShape columns");
    }

    private async Task<string?> StoredAsync(string table, Guid id)
    {
        await using var db = new GeoAssetsDbContext(fixture.CreateOptions());
        var query = string.Equals(table, "layer", StringComparison.Ordinal)
            ? db.Database.SqlQuery<string?>($"""SELECT "MarkerShape" AS "Value" FROM layer WHERE "Id" = {id}""")
            : db.Database.SqlQuery<string?>($"""SELECT "MarkerShape" AS "Value" FROM asset_type WHERE "Id" = {id}""");
        return (await query.ToListAsync()).Single();
    }

    private async Task SetStoredAsync(string table, Guid id, string stored)
    {
        await using var db = new GeoAssetsDbContext(fixture.CreateOptions());
        var updated = string.Equals(table, "layer", StringComparison.Ordinal)
            ? await db.Database.ExecuteSqlAsync($"""UPDATE layer SET "MarkerShape" = {stored} WHERE "Id" = {id}""")
            : await db.Database.ExecuteSqlAsync($"""UPDATE asset_type SET "MarkerShape" = {stored} WHERE "Id" = {id}""");
        updated.Should().Be(1);
    }

    private static async Task<List<string>> ShapeColumnsAsync(GeoAssetsDbContext db)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT table_name || ':' || data_type || ':' || character_maximum_length || ':' || is_nullable || ':' || coalesce(column_default, '')
            FROM information_schema.columns
            WHERE table_name IN ('asset_type', 'layer') AND column_name = 'MarkerShape'
            ORDER BY table_name
            """;
        var columns = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            columns.Add(reader.GetString(0));
        return columns;
    }
}
