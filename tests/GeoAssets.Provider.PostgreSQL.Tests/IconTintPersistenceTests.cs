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
/// XD01-510 — the <c>AddIconTint</c> migration and the nullable <c>boolean</c> <c>"IconTint"</c> columns of <c>layer</c> and
/// <c>asset_type</c> behind <see cref="Layer.IconTint"/>/<see cref="AssetType.IconTint"/>: <c>null</c>, <c>true</c> and
/// <c>false</c> are each stored as such and read back by a fresh provider, the seeded rows set none, the migration adds and
/// drops exactly the two columns (no default, no table rewrite), and the model has no pending change.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class IconTintPersistenceTests(PostgresContainerFixture fixture)
{
    private const string TintMigration = "20261201174906_AddIconTint";
    private const string PreviousMigration = "20261201162154_AddMarkerShapes";

    private sealed class ExposedMigration : AddIconTint
    {
        public new void Up(MigrationBuilder migrationBuilder) => base.Up(migrationBuilder);
        public new void Down(MigrationBuilder migrationBuilder) => base.Down(migrationBuilder);
    }

    private static PostgresAssetProvider CreateSut(DbContextOptions<GeoAssetsDbContext> options) =>
        new(new GeoAssetsDbContext(options), options, NullLogger<PostgresAssetProvider>.Instance, TimeProvider.System);

    public static TheoryData<bool?> Tints() => [null, true, false];

    [Theory]
    [MemberData(nameof(Tints))]
    public async Task AddAssetType_ThenReadFromAFreshProvider_RoundTripsTheTint(bool? tint)
    {
        var assetType = new AssetType
        {
            Name = $"Tint {tint?.ToString() ?? "null"}",
            MarkerShape = MarkerShape.Icon,
            IconUrl = "/icons/pole.svg",
            IconTint = tint,
        };
        try
        {
            await using (var writer = CreateSut(fixture.CreateOptions()))
                writer.AddAssetType(assetType);

            await using var reader = CreateSut(fixture.CreateOptions());
            var reloaded = reader.GetAssetTypes().Single(t => t.Id == assetType.Id);

            reloaded.IconTint.Should().Be(tint);
            reloaded.MarkerShape.Should().Be(MarkerShape.Icon);
            reloaded.IconUrl.Should().Be("/icons/pole.svg");
            (await StoredAsync("asset_type", assetType.Id)).Should().Be(tint);
        }
        finally
        {
            await using var cleanup = CreateSut(fixture.CreateOptions());
            cleanup.DeleteAssetType(assetType.Id);
        }
    }

    [Theory]
    [MemberData(nameof(Tints))]
    public async Task AddLayer_ThenReadFromAFreshProvider_RoundTripsTheTint(bool? tint)
    {
        var layer = new Layer
        {
            Name = $"Tint layer {tint?.ToString() ?? "null"}",
            GeometryType = GeometryType.Point,
            MarkerShape = MarkerShape.Icon,
            IconUrl = "/icons/pole.png",
            IconTint = tint,
        };
        try
        {
            await using (var writer = CreateSut(fixture.CreateOptions()))
                writer.AddLayer(layer);

            await using var reader = CreateSut(fixture.CreateOptions());
            var reloaded = reader.GetLayers().Single(l => l.Id == layer.Id);

            reloaded.IconTint.Should().Be(tint);
            reloaded.IconUrl.Should().Be("/icons/pole.png");
            (await StoredAsync("layer", layer.Id)).Should().Be(tint);
        }
        finally
        {
            await using var cleanup = CreateSut(fixture.CreateOptions());
            cleanup.DeleteLayer(layer.Id);
        }
    }

    [Fact]
    public async Task TheSameProvider_SeesANewTint_AfterItsOwnWrite()
    {
        var assetType = new AssetType { Name = "Tint cached", IconUrl = "/icons/pole.svg", IconTint = true };
        var layer = new Layer { Name = "Tint cached layer", GeometryType = GeometryType.Point, IconTint = false };
        await using var sut = CreateSut(fixture.CreateOptions());
        try
        {
            sut.GetAssetTypes().Should().NotContain(t => t.Id == assetType.Id, "warms the catalog cache first");

            sut.AddAssetType(assetType);
            sut.AddLayer(layer);

            sut.GetAssetTypes().Single(t => t.Id == assetType.Id).IconTint.Should().BeTrue();
            sut.GetLayers().Single(l => l.Id == layer.Id).IconTint.Should().BeFalse();
        }
        finally
        {
            sut.DeleteLayer(layer.Id);
            sut.DeleteAssetType(assetType.Id);
        }
    }

    [Fact]
    public async Task SeededAssetTypesAndLayers_SetNoTint()
    {
        await using var sut = CreateSut(fixture.CreateOptions());

        var seededTypes = sut.GetAssetTypes().Where(t => t.IsBuiltIn).ToList();

        seededTypes.Should().NotBeEmpty();
        seededTypes.Should().OnlyContain(t => t.IconTint == null);
        sut.GetLayers().Where(l => !l.Name.StartsWith("Tint", StringComparison.Ordinal))
            .Should().OnlyContain(l => l.IconTint == null, "every existing layer keeps drawing its icon as before");
    }

    [Fact]
    public async Task Migration_AppliedByTheFixture_AddedTwoNullableBooleanColumns_WithoutADefault()
    {
        await using var db = new GeoAssetsDbContext(fixture.CreateOptions());

        (await db.Database.GetAppliedMigrationsAsync()).Should().Contain(TintMigration);
        (await TintColumnsAsync(db)).Should().Equal(
            "asset_type:boolean:YES:",
            "layer:boolean:YES:");
    }

    [Fact]
    public async Task Migration_DownDropsTheColumns_AndUpRestoresThem()
    {
        await using var db = new GeoAssetsDbContext(fixture.CreateOptions());
        var migrator = db.GetService<IMigrator>();

        try
        {
            await migrator.MigrateAsync(PreviousMigration);
            (await TintColumnsAsync(db)).Should().BeEmpty();
        }
        finally
        {
            // Back to the head of the chain: the collection shares one database.
            await migrator.MigrateAsync();
        }

        (await TintColumnsAsync(db)).Should().HaveCount(2);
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
            .Select(o => (o.Table, o.Name, o.ClrType, o.ColumnType, o.IsNullable, o.DefaultValue, o.DefaultValueSql))
            .Should().BeEquivalentTo(new[]
            {
                ("layer", "IconTint", typeof(bool), (string?)"boolean", true, (object?)null, (string?)null),
                ("asset_type", "IconTint", typeof(bool), (string?)"boolean", true, (object?)null, (string?)null),
            });
        down.Operations.Should().AllBeOfType<DropColumnOperation>();
        down.Operations.Cast<DropColumnOperation>().Select(o => (o.Table, o.Name))
            .Should().BeEquivalentTo(new[] { ("layer", "IconTint"), ("asset_type", "IconTint") });
    }

    [Fact]
    public async Task TheModel_HasNoPendingChanges_ForTheTintColumns()
    {
        await using var db = new GeoAssetsDbContext(fixture.CreateOptions());

        db.Database.HasPendingModelChanges().Should().BeFalse("the snapshot carries both IconTint columns");
        foreach (var table in new[] { "asset_type", "layer" })
        {
            var property = db.Model.GetEntityTypes().Single(e => string.Equals(e.GetTableName(), table, StringComparison.Ordinal)).FindProperty("IconTint");
            property.Should().NotBeNull(table);
            property!.IsNullable.Should().BeTrue(table);
            property.ClrType.Should().Be<bool?>(table);
        }
    }

    private async Task<bool?> StoredAsync(string table, Guid id)
    {
        await using var db = new GeoAssetsDbContext(fixture.CreateOptions());
        var query = string.Equals(table, "layer", StringComparison.Ordinal)
            ? db.Database.SqlQuery<bool?>($"""SELECT "IconTint" AS "Value" FROM layer WHERE "Id" = {id}""")
            : db.Database.SqlQuery<bool?>($"""SELECT "IconTint" AS "Value" FROM asset_type WHERE "Id" = {id}""");
        return (await query.ToListAsync()).Single();
    }

    private static async Task<List<string>> TintColumnsAsync(GeoAssetsDbContext db)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT table_name || ':' || data_type || ':' || is_nullable || ':' || coalesce(column_default, '')
            FROM information_schema.columns
            WHERE table_name IN ('asset_type', 'layer') AND column_name = 'IconTint'
            ORDER BY table_name
            """;
        var columns = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            columns.Add(reader.GetString(0));
        return columns;
    }
}
