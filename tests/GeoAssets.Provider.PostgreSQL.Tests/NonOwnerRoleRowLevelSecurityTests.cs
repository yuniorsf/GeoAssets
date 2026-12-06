using System.Globalization;
using FluentAssertions;
using GeoAssets.Core.Classification;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Rendering;
using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Provider.PostgreSQL.Repositories;
using GeoAssets.Provider.PostgreSQL.Tests.TestDoubles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// XD01-601 — the provider's real read and write paths connecting as <see cref="AppRole"/>: a role that is neither a
/// superuser nor the tables' owner and has <c>NOBYPASSRLS</c>, with the DML grants production gives the hosts' role, so
/// every row-level security policy applies (the collection's own connection is the owner, which they don't). The data is
/// written as the owner (<see cref="GrantReadWorld"/>): organization A (the caller), B and C, and a shared feature. Proves
/// that A reads its own and the shared features and nothing of B or C; a read grant (XD01-497) adds B whole or only its
/// <c>scopeId</c> rows, in vector tiles (discrete and rolled-up aggregates), renders and classifications; an organization's
/// catalog writes its own features, the shared mutation batch (XD01-507) the shared ones, while an organization's or a
/// grantee's session cannot write a shared or a granted row; and the tile cell compaction folds every organization's
/// changes.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class NonOwnerRoleRowLevelSecurityTests(PostgresContainerFixture fixture)
{
    /// <summary>The hosts' production role: <c>LOGIN NOSUPERUSER NOBYPASSRLS</c>, owner of nothing, DML on every table.</summary>
    public const string AppRole = "xd601_app";

    private const string AppRolePassword = "xd601_app";

    private static readonly SemaphoreSlim GrantLock = new(1, 1);
    private static readonly HashSet<string> GrantedDatabases = new(StringComparer.Ordinal);

    private static FeatureReadGrant Unscoped(Guid organization) => new(organization, null);

    private static FeatureReadGrant Scoped(Guid organization, params string[] scopes) => new(organization, scopes);

    // ── The role ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheRole_IsNeitherSuperuserNorOwner_AndDoesNotBypassRowLevelSecurity()
    {
        await using var connection = new NpgsqlConnection(await AppConnectionStringAsync());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT r.rolsuper, r.rolbypassrls, (SELECT count(*) FROM pg_tables t WHERE t.schemaname = 'public' AND t.tableowner = current_user)
            FROM pg_roles r WHERE r.rolname = current_user
            """, connection);
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();

        reader.GetBoolean(0).Should().BeFalse();
        reader.GetBoolean(1).Should().BeFalse();
        reader.GetInt64(2).Should().Be(0);
    }

    // ── Vector tiles ──────────────────────────────────────────────────────────

    [Fact]
    public async Task ATile_WithoutAGrant_HoldsTheOwnAndTheSharedFeatures_NeverAnotherOrganizations()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        (await TileIdsAsync(await TileSourceAsync(world.OrgA, grants: null), world)).Should().BeEquivalentTo(world.OwnAndShared);
    }

    [Fact]
    public async Task ATile_WithAnUnscopedGrant_AddsTheGrantedOrganizationWhole()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        (await TileIdsAsync(await TileSourceAsync(world.OrgA, new FixedReadGrants(Unscoped(world.OrgB))), world))
            .Should().BeEquivalentTo([.. world.OwnAndShared, .. world.AllOfB]);
    }

    [Fact]
    public async Task ATile_WithAScopedGrant_AddsOnlyTheScopesRows()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        (await TileIdsAsync(await TileSourceAsync(world.OrgA, new FixedReadGrants(Scoped(world.OrgB, "s1"))), world))
            .Should().BeEquivalentTo([.. world.OwnAndShared, world.BS1], "never B's s2, unscoped or other-key feature, never C's s1");
    }

    [Fact]
    public async Task AnOrganizationLessTile_HoldsTheSharedFeaturesOnly()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        (await TileIdsAsync(await TileSourceAsync(organization: null, grants: null), world)).Should().Equal(world.Shared);
    }

    [Theory]
    [InlineData(false, 7)]
    [InlineData(true, 4)]
    public async Task AtACellRollupZoom_AnAggregate_CountsTheOwnSharedAndGrantedFeatures(bool scoped, long expected)
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);
        var policy = new LodPolicy(
            LodThresholds.VectorOnly,
            new Dictionary<string, LodThresholds>(StringComparer.Ordinal) { [world.Poles] = new(GrantReadWorld.Zoom + 1, GrantReadWorld.Zoom + 1) });
        var grant = scoped ? Scoped(world.OrgB, "s1") : Unscoped(world.OrgB);
        var shift = GrantReadWorld.Zoom - PostgresVectorTileSource.CellRollupMaxZoom;
        var parent = new TileAddress(PostgresVectorTileSource.CellRollupMaxZoom, world.Tile.X >> shift, world.Tile.Y >> shift);

        var sut = await TileSourceAsync(world.OrgA, new FixedReadGrants(grant), policy);
        var payload = await sut.GetVectorTileAsync(new TileRequest(new TileLayerSet("test", [world.Poles]), parent), CancellationToken.None);

        MvtTile.Decode(payload.Content)[world.Poles].Features
            .Sum(f => Convert.ToInt64(f.Properties["count"], CultureInfo.InvariantCulture))
            .Should().Be(expected, "the rollup's rows of A, of the shared features and of what the grant adds — never C's");
    }

    // ── Renders and classifications ───────────────────────────────────────────

    [Fact]
    public async Task ARender_WithAScopedGrant_ReadsTheOwnSharedAndScopedFeatures()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);
        var sut = new PostgresAssetRenderQuery(
            await AppOptionsAsync(), new FakeTenantContext(world.OrgA), world.Styling, TimeProvider.System,
            new FixedReadGrants(Scoped(world.OrgB, "s1")));

        var rendered = await sut.GetRenderableAsync(world.Whole, new RenderQueryOptions(), CancellationToken.None);

        rendered.Select(f => f.Id).Should().BeEquivalentTo([.. world.OwnAndShared, world.BS1]);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task AClassification_CountsWhatTheGrantAdds(bool granted, long s1)
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);
        var sut = new PostgresAttributeClassificationQuery(
            await AppOptionsAsync(), new FakeTenantContext(world.OrgA), TimeProvider.System,
            granted ? new FixedReadGrants(Scoped(world.OrgB, "s1")) : null);

        var result = await sut.ClassifyAsync(
            world.Poles, new AttributeClassificationRequest(GrantReadWorld.ScopeKey, AttributeClassificationMethod.UniqueValues), CancellationToken.None);

        result.Classes.Should().ContainSingle().Which.Count.Should().Be(s1, "A's s1 feature, plus B's when granted — never C's");
    }

    // ── Writes ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnOrganizationsCatalog_WritesReadsAndDeletesItsOwnFeature_AndReadsTheSharedOnes()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);
        var options = await AppOptionsAsync();
        await using var shared = SharedProvider(options);
        await using var catalogs = new PostgresOrganizationAssetCatalogs(options, shared, NullLoggerFactory.Instance, TimeProvider.System);
        var catalog = await catalogs.GetForOrganizationAsync(world.OrgA, CancellationToken.None);
        var id = "xd601-own-" + Guid.NewGuid().ToString("N")[..12];

        catalog.Add(Point(id, world, ("scopeId", "s9")));
        catalog.GetById(id)!.Properties.OrganizationId.Should().Be(world.OrgA);
        catalog.GetById(world.Shared).Should().NotBeNull("an organization's catalog reads the shared features");
        catalog.GetById(world.BS1).Should().BeNull();

        var renamed = catalog.GetById(id)!;
        renamed.Properties.Name = "renamed";
        catalog.Update(renamed);
        catalog.Delete(id);

        (await OwnerScalarAsync(owner => new NpgsqlCommand("SELECT count(*) FROM geo_entity WHERE \"Id\" = @id", owner), ("id", id))).Should().Be(0);
    }

    [Fact]
    public async Task TheSharedMutationBatch_WritesASharedFeature_AndAnOrganizationsBatchItsOwn()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);
        var sut = new PostgresAssetMutationBatchApplier(await AppOptionsAsync(), NullLoggerFactory.Instance, TimeProvider.System);
        var sharedId = "xd601-shared-" + Guid.NewGuid().ToString("N")[..12];
        var ownId = "xd601-batch-" + Guid.NewGuid().ToString("N")[..12];

        try
        {
            await sut.ApplySharedAsync(Batch(Guid.Empty, Upsert(sharedId, world.Poles)), CancellationToken.None);
            await sut.ApplySharedAsync(Batch(Guid.Empty, SetAttributes(world.Shared, ("state", "inspected"))), CancellationToken.None);
            await sut.ApplyAsync(Batch(world.OrgA, Upsert(ownId, world.Poles)), CancellationToken.None);

            (await OwnerOrganizationAsync(sharedId)).Should().Be(Guid.Empty);
            (await OwnerOrganizationAsync(ownId)).Should().Be(world.OrgA);
            (await OwnerScalarAsync(owner => new NpgsqlCommand("SELECT count(*) FROM geo_entity_attribute WHERE \"EntityId\" = @id AND \"Key\" = 'state'", owner), ("id", world.Shared)))
                .Should().Be(1, "the shared batch updated the shared feature and its attribute rows");
        }
        finally
        {
            await OwnerNonQueryAsync(owner => new NpgsqlCommand("DELETE FROM geo_entity WHERE \"Id\" = ANY(@ids)", owner), ("ids", new[] { sharedId, ownId }));
        }
    }

    [Fact]
    public async Task AnOrganizationsBatch_CannotTouchASharedOrAGrantedFeature()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);
        var sut = new PostgresAssetMutationBatchApplier(await AppOptionsAsync(), NullLoggerFactory.Instance, TimeProvider.System);

        var onShared = () => sut.ApplyAsync(Batch(world.OrgA, SetAttributes(world.Shared, ("state", "x"))), CancellationToken.None);
        var onGranted = () => sut.ApplyAsync(Batch(world.OrgA, SetAttributes(world.BS1, ("state", "x"))), CancellationToken.None);

        await onShared.Should().ThrowAsync<Exception>();
        await onGranted.Should().ThrowAsync<Exception>();
        (await OwnerScalarAsync(owner => new NpgsqlCommand("SELECT count(*) FROM geo_entity_attribute WHERE \"EntityId\" = ANY(@ids) AND \"Key\" = 'state'", owner), ("ids", new[] { world.Shared, world.BS1 })))
            .Should().Be(0);
    }

    [Fact]
    public async Task ASessionsWrites_StayWithinItsOrganization_WhateverItReads()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);
        await using var connection = await OpenAppConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await StampAsync(connection, transaction, world.OrgA, wholeOrganizations: [world.OrgB], scopedKeys: [$"{world.OrgC:D}|s1"]);

        (await ScalarAsync(new NpgsqlCommand("SELECT count(*) FROM geo_entity WHERE \"Id\" = ANY(@ids)", connection, transaction),
                ("ids", new[] { world.Shared, world.BS1, world.BS2, world.CS1, world.CS2, world.CUnscoped })))
            .Should().Be(4, "the shared feature, B whole and C's s1 feature are read — not C's s2 or unscoped ones");
        (await ScalarAsync(new NpgsqlCommand("SELECT count(*) FROM geo_entity_attribute WHERE \"EntityId\" = ANY(@ids)", connection, transaction),
                ("ids", new[] { world.CS1, world.CS2 })))
            .Should().Be(1, "an attribute row is read exactly when its feature is");
        (await NonQueryAsync(new NpgsqlCommand("UPDATE geo_entity SET \"Name\" = 'x' WHERE \"Id\" = ANY(@ids)", connection, transaction), ("ids", new[] { world.Shared, world.BS1, world.CS1 })))
            .Should().Be(0, "reading a shared or a granted row never makes it writable");
        (await NonQueryAsync(new NpgsqlCommand("DELETE FROM geo_entity_attribute WHERE \"EntityId\" = ANY(@ids)", connection, transaction), ("ids", new[] { world.BS1, world.CS1 })))
            .Should().Be(0);
        (await NonQueryAsync(new NpgsqlCommand("DELETE FROM geo_entity WHERE \"Id\" = ANY(@ids)", connection, transaction), ("ids", new[] { world.Shared, world.BS1 })))
            .Should().Be(0);

        var refused = await RefusalAsync(
            new NpgsqlCommand(
                """
                INSERT INTO geo_entity ("Id", "Name", "AssetTypeId", "OrganizationId")
                VALUES ('xd601-minted', 'x', @type, '00000000-0000-0000-0000-000000000000')
                """, connection, transaction),
            ("type", world.Poles));
        refused.Should().NotBeNull("an organization's session cannot mint a shared feature");
        refused!.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task ASessionThatNeverSetAnOrganization_SeesNothing()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);
        var unpooled = new NpgsqlConnectionStringBuilder(await AppConnectionStringAsync()) { Pooling = false };
        await using var connection = new NpgsqlConnection(unpooled.ConnectionString);
        await connection.OpenAsync();

        (await ScalarAsync(new NpgsqlCommand("SELECT count(*) FROM geo_entity WHERE \"Id\" = ANY(@ids)", connection), ("ids", new[] { world.Shared, world.OwnA })))
            .Should().Be(0, "with no organization the policies match nothing — not even the shared rows");
    }

    // ── Asset types ───────────────────────────────────────────────────────────

    [Fact]
    public async Task TheSharedCatalog_ReadsAndWritesEveryOrganizationsAssetTypes_AnOrganizationOnlyItsOwn()
    {
        var organization = Guid.NewGuid();
        var type = new AssetType { Id = Guid.NewGuid(), Name = "xd601 " + Guid.NewGuid().ToString("N"), OrganizationId = organization };
        var options = await AppOptionsAsync();

        await using (var shared = SharedProvider(options))
        {
            shared.AddAssetType(type);
            shared.GetAssetTypes().Should().Contain(t => t.Id == type.Id, "the shared catalog holds every organization's types");
        }

        await using var connection = await OpenAppConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await StampAsync(connection, transaction, Guid.NewGuid());
        (await ScalarAsync(new NpgsqlCommand("SELECT count(*) FROM asset_type WHERE \"Id\" = @id", connection, transaction), ("id", type.Id)))
            .Should().Be(0, "another organization never reads it");
        var refused = await RefusalAsync(new NpgsqlCommand(
            """INSERT INTO asset_type ("Id", "Name", "IsBuiltIn", "IsProtected", "OrganizationId") VALUES (gen_random_uuid(), 'minted', false, false, '00000000-0000-0000-0000-000000000000')""",
            connection, transaction));
        refused.Should().NotBeNull("an organization's session cannot mint a shared asset type");
        refused!.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);

        await OwnerNonQueryAsync(owner => new NpgsqlCommand("DELETE FROM asset_type WHERE \"Id\" = @id", owner), ("id", type.Id));
    }

    // ── Tile cell compaction ──────────────────────────────────────────────────

    [Fact]
    public async Task TheCompaction_FoldsEveryOrganizationsChanges()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);
        const string Pending = "SELECT count(*) FROM geo_entity_tile_cell_change WHERE \"OrganizationId\" = ANY(@orgs)";
        var organizations = new[] { world.OrgA, world.OrgB, world.OrgC, Guid.Empty };
        (await OwnerScalarAsync(owner => new NpgsqlCommand(Pending, owner), ("orgs", organizations))).Should().BeGreaterThan(0);

        var compaction = new PostgresTileCellCompaction(await AppConnectionStringAsync());
        for (var round = 0; round < 100 && await compaction.CompactAsync(CancellationToken.None) > 0; round++)
        {
        }

        (await OwnerScalarAsync(owner => new NpgsqlCommand(Pending, owner), ("orgs", organizations))).Should().Be(0, "the definer function folds what this role can't see");
        (await OwnerScalarAsync(owner => new NpgsqlCommand("SELECT count(*) FROM geo_entity_tile_cell WHERE \"OrganizationId\" = ANY(@orgs) AND \"AssetTypeId\" = @type AND \"Count\" > 0", owner),
            ("orgs", new[] { world.OrgB, world.OrgC }), ("type", world.Poles)))
            .Should().BeGreaterThan(0);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary><see cref="AppRole"/>'s connection string to the collection's database, its role and grants made first.</summary>
    private async Task<string> AppConnectionStringAsync()
    {
        await GrantLock.WaitAsync();
        try
        {
            if (GrantedDatabases.Add(fixture.ConnectionString))
            {
                await using var connection = new NpgsqlConnection(fixture.ConnectionString);
                await connection.OpenAsync();
                await using var grant = new NpgsqlCommand(
                    $"""
                    DO $$
                    BEGIN
                        CREATE ROLE {AppRole} LOGIN PASSWORD '{AppRolePassword}' NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE;
                    EXCEPTION WHEN duplicate_object OR unique_violation THEN NULL;
                    END
                    $$;
                    GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO {AppRole};
                    GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO {AppRole};
                    """, connection);
                await grant.ExecuteNonQueryAsync();
            }
        }
        finally
        {
            GrantLock.Release();
        }

        return new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Username = AppRole, Password = AppRolePassword }.ConnectionString;
    }

    private async Task<DbContextOptions<GeoAssetsDbContext>> AppOptionsAsync() =>
        new DbContextOptionsBuilder<GeoAssetsDbContext>()
            .UseNpgsql(await AppConnectionStringAsync(), npgsql => npgsql.UseNetTopologySuite())
            .Options;

    private async Task<PostgresVectorTileSource> TileSourceAsync(Guid? organization, IFeatureReadGrants? grants, ILodPolicy? policy = null) =>
        new(await AppOptionsAsync(), organization is { } id ? new FakeTenantContext(id) : null, policy, TimeProvider.System, budget: null, grants);

    private static async Task<IReadOnlyList<string>> TileIdsAsync(PostgresVectorTileSource sut, GrantReadWorld world)
    {
        var payload = await sut.GetVectorTileAsync(world.Request(), CancellationToken.None);
        if (payload.IsEmpty) return [];

        var tile = MvtTile.Decode(payload.Content);
        return tile.LayerNames.Contains(world.Poles, StringComparer.Ordinal) ? [.. tile[world.Poles].Ids] : [];
    }

    /// <summary>The tenantless shared catalog, as the kernel builds it, on <paramref name="options"/>.</summary>
    private static PostgresAssetProvider SharedProvider(DbContextOptions<GeoAssetsDbContext> options) =>
        new(new GeoAssetsDbContext(options), options, NullLogger<PostgresAssetProvider>.Instance, TimeProvider.System);

    private static GeoFeature Point(string id, GrantReadWorld world, params (string Key, string Value)[] attributes) => new()
    {
        Id = id,
        Geometry = new GeoPoint(world.CenterLon, world.CenterLat),
        Properties = new GeoFeatureProperties
        {
            Name = id,
            AssetTypeId = world.Poles,
            CustomAttributes = attributes.ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal),
        },
    };

    private static AssetFeatureMutationItem Upsert(string featureId, string assetType) => new(
        FeatureId: featureId,
        MutationKind: AssetMutationKind.UpsertFeature,
        Name: featureId,
        AssetTypeId: assetType,
        Description: string.Empty,
        LayerId: string.Empty,
        Geometry: AssetGeometrySnapshot.Point(-38.5, -12.9),
        TopologyEdges: [],
        CustomAttributes: new Dictionary<string, string>(StringComparer.Ordinal));

    private static AssetFeatureMutationItem SetAttributes(string featureId, params (string Key, string Value)[] attributes) => new(
        FeatureId: featureId,
        MutationKind: AssetMutationKind.UpdateAttributes,
        Name: string.Empty,
        AssetTypeId: string.Empty,
        Description: string.Empty,
        LayerId: string.Empty,
        Geometry: null,
        TopologyEdges: [],
        CustomAttributes: attributes.ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal));

    private static AssetMutationBatchRequestedEvent Batch(Guid organizationId, params AssetFeatureMutationItem[] mutations) =>
        AssetMutationBatchRequestedEvent.Create(
            catalogInstanceId: "default",
            organizationId: organizationId,
            requestedByService: "tests",
            performedByUserId: "operator-1",
            mutations: mutations,
            timeProvider: TimeProvider.System,
            batchId: Guid.NewGuid(),
            sourceOrderId: null,
            correlationId: "xd01-601");

    private async Task<NpgsqlConnection> OpenAppConnectionAsync()
    {
        var connection = new NpgsqlConnection(await AppConnectionStringAsync());
        await connection.OpenAsync();
        return connection;
    }

    /// <summary>
    /// Stamps <paramref name="transaction"/> as the hosts do: the organization, then — as <c>FeatureReadScope</c> does for a
    /// widened read — the organizations read whole and the <c>{organization}|{scope}</c> keys.
    /// </summary>
    private static async Task StampAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid organization, Guid[]? wholeOrganizations = null, string[]? scopedKeys = null)
    {
        await using var stamp = new NpgsqlCommand(
            """
            SELECT set_config('app.current_organization_id', @org, true),
                   set_config('app.read_grant_organizations', @orgs::text, true),
                   set_config('app.read_grant_scopes', @scopes::text, true)
            """, connection, transaction);
        stamp.Parameters.Add(new NpgsqlParameter("org", organization.ToString()));
        stamp.Parameters.Add(new NpgsqlParameter("orgs", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Uuid) { Value = wholeOrganizations ?? [] });
        stamp.Parameters.Add(new NpgsqlParameter("scopes", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text) { Value = scopedKeys ?? [] });
        await stamp.ExecuteNonQueryAsync();
    }

    private static async Task<long> ScalarAsync(NpgsqlCommand command, params (string Name, object Value)[] parameters)
    {
        await using (command)
        {
            Bind(command, parameters);
            return Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
        }
    }

    private static async Task<int> NonQueryAsync(NpgsqlCommand command, params (string Name, object Value)[] parameters)
    {
        await using (command)
        {
            Bind(command, parameters);
            return await command.ExecuteNonQueryAsync();
        }
    }

    /// <summary>The <see cref="PostgresException"/> <paramref name="command"/> fails with; <c>null</c> when it succeeds.</summary>
    private static async Task<PostgresException?> RefusalAsync(NpgsqlCommand command, params (string Name, object Value)[] parameters)
    {
        try
        {
            await NonQueryAsync(command, parameters);
            return null;
        }
        catch (PostgresException ex)
        {
            return ex;
        }
    }

    private static void Bind(NpgsqlCommand command, (string Name, object Value)[] parameters)
    {
        foreach (var (name, value) in parameters)
            command.Parameters.Add(new NpgsqlParameter(name, value));
    }

    private async Task<long> OwnerScalarAsync(Func<NpgsqlConnection, NpgsqlCommand> command, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        return await ScalarAsync(command(connection), parameters);
    }

    private async Task OwnerNonQueryAsync(Func<NpgsqlConnection, NpgsqlCommand> command, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await NonQueryAsync(command(connection), parameters);
    }

    private async Task<Guid> OwnerOrganizationAsync(string id)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT \"OrganizationId\" FROM geo_entity WHERE \"Id\" = @id", connection);
        command.Parameters.Add(new NpgsqlParameter("id", id));
        return (Guid)(await command.ExecuteScalarAsync())!;
    }
}
