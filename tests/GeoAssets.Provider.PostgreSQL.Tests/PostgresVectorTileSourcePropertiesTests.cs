using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Rendering;
using GeoAssets.Provider.PostgreSQL.Repositories;
using GeoAssets.Provider.PostgreSQL.Tests.TestDoubles;
using Xunit;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// XD01-512 — <see cref="PostgresVectorTileSource"/> with <see cref="TileRequest.Properties"/>, against the collection's
/// migrated PostGIS instance: the requested custom attributes are carried by each discrete feature next to its rules' keys;
/// a request without them (or with none, or with keys no feature has) is the same tile byte for byte; a reserved name is never
/// added twice nor overrides the feature's own; the aggregate tier is untouched; and a grant-scoped caller sees them only on
/// the rows its grants let it read (XD01-497's <c>FeatureReadScope</c> unchanged).
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class PostgresVectorTileSourcePropertiesTests(PostgresContainerFixture fixture)
{
    private PostgresVectorTileSource NewSut(Guid? organization, ILodPolicy? policy = null, IFeatureReadGrants? grants = null) =>
        new(fixture.CreateOptions(), organization is { } id ? new FakeTenantContext(id) : null, policy, TimeProvider.System, budget: null, grants);

    private static async Task<byte[]> BytesAsync(PostgresVectorTileSource sut, TileRequest request)
    {
        var payload = await sut.GetVectorTileAsync(request, CancellationToken.None);
        payload.ContentType.Should().Be(TileFormats.MapboxVectorTileContentType);
        return payload.Content.ToArray();
    }

    private static async Task<MvtTile> TileAsync(PostgresVectorTileSource sut, TileRequest request) =>
        MvtTile.Decode(await BytesAsync(sut, request));

    // ── Discrete features ─────────────────────────────────────────────────────

    [Fact]
    public async Task RequestedProperties_AreCarriedNextToTheRulesKeys()
    {
        await using var world = await VectorTileWorld.SeedAsync(fixture);

        var tile = await TileAsync(NewSut(world.OrgA), world.Request(world.Poles, world.Lines) with { Properties = ["other"] });

        tile[world.Poles].ById(world.PoleA).Properties.Should().Equal(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["id"] = world.PoleA,
            ["name"] = $"name {world.PoleA}",
            ["assetTypeId"] = world.Poles,
            ["layerId"] = world.OverrideLayerId.ToString(),
            ["status"] = "ok",
            ["other"] = "x",
        });
        tile[world.Poles].ById(world.PoleA2).Properties.Should().Contain("status", "bad").And.NotContainKey("other", "the feature has no such attribute");
    }

    [Fact]
    public async Task RequestedProperties_ReachATypeWithoutLayerRules()
    {
        await using var world = await VectorTileWorld.SeedAsync(fixture);

        var tile = await TileAsync(NewSut(world.OrgA), world.Request(world.Poles, world.Lines) with { Properties = ["status"] });

        tile[world.Lines].ById(world.LineA).Properties.Should().Contain("status", "ok");
        tile[world.Lines].ById(world.LineA).Properties.Keys.Should().BeEquivalentTo(["id", "name", "assetTypeId", "status"]);
    }

    [Fact]
    public async Task RequestedProperties_NeverChangeWhichFeaturesAreDrawn()
    {
        await using var world = await VectorTileWorld.SeedAsync(fixture);
        var sut = NewSut(world.OrgA);

        var plain = await TileAsync(sut, world.Request(world.Poles, world.Lines));
        var withProps = await TileAsync(sut, world.Request(world.Poles, world.Lines) with { Properties = ["other", "status"] });

        withProps.LayerNames.Should().Equal(plain.LayerNames);
        foreach (var layer in plain.LayerNames)
            withProps[layer].Ids.Should().Equal(plain[layer].Ids);
    }

    [Fact]
    public async Task AReservedName_IsNeverAddedTwice_NorOverridesTheFeaturesOwn()
    {
        await using var world = await VectorTileWorld.SeedAsync(fixture);

        var tile = await TileAsync(
            NewSut(world.OrgA),
            world.Request(world.Poles) with { Properties = ["name", "id", "assetTypeId", "layerId", "other"] });

        var pole = tile[world.Poles].ById(world.PoleA).Properties;
        pole["name"].Should().Be($"name {world.PoleA}", "PoleA's custom 'name' attribute (\"spoofed\") never replaces its name");
        pole["id"].Should().Be(world.PoleA);
        pole["other"].Should().Be("x");
        pole.Keys.Should().OnlyHaveUniqueItems().And.HaveCount(6);
    }

    // ── Byte identity ─────────────────────────────────────────────────────────

    [Fact]
    public async Task WithoutProperties_OrWithNone_OrWithKeysNoFeatureHas_TheTileIsTheSameBytes()
    {
        await using var world = await VectorTileWorld.SeedAsync(fixture);
        var sut = NewSut(world.OrgA);
        var request = world.Request(world.Poles, world.Lines);

        var plain = await BytesAsync(sut, request);
        var none = await BytesAsync(sut, request with { Properties = [] });
        var unknown = await BytesAsync(sut, request with { Properties = ["no_such_attribute"] });
        var reservedOnly = await BytesAsync(sut, request with { Properties = ["name", "id"] });

        plain.Should().NotBeEmpty();
        none.Should().Equal(plain);
        unknown.Should().Equal(plain);
        reservedOnly.Should().Equal(plain);
    }

    [Fact]
    public async Task ARulesKeyAskedForAgain_IsTheSameTile()
    {
        await using var world = await VectorTileWorld.SeedAsync(fixture);
        var sut = NewSut(world.OrgA);
        var request = world.Request(world.Poles);

        var plain = await BytesAsync(sut, request);
        var again = await BytesAsync(sut, request with { Properties = ["status"] });

        again.Should().Equal(plain, "the pole type's rule reads 'status' already");
    }

    [Fact]
    public async Task WithProperties_TheTileDiffers()
    {
        await using var world = await VectorTileWorld.SeedAsync(fixture);
        var sut = NewSut(world.OrgA);
        var request = world.Request(world.Poles);

        var plain = await BytesAsync(sut, request);
        var withProps = await BytesAsync(sut, request with { Properties = ["other"] });

        withProps.Should().NotEqual(plain);
    }

    // ── Aggregate tier ────────────────────────────────────────────────────────

    [Fact]
    public async Task AnAggregateLayer_IgnoresRequestedProperties()
    {
        await using var world = await VectorTileWorld.SeedAsync(fixture);
        var policy = new LodPolicy(
            LodThresholds.VectorOnly,
            new Dictionary<string, LodThresholds>(StringComparer.Ordinal) { [world.Poles] = new(VectorTileWorld.Zoom + 1, VectorTileWorld.Zoom + 1) });
        var sut = NewSut(world.OrgA, policy);
        var request = world.Request(world.Poles);

        var plain = await BytesAsync(sut, request);
        var withProps = await BytesAsync(sut, request with { Properties = ["other", "status"] });

        withProps.Should().Equal(plain);
        MvtTile.Decode(withProps)[world.Poles].Features.Should().OnlyContain(
            f => f.Properties.Keys.Order(StringComparer.Ordinal).SequenceEqual(new[] { "assetTypeId", "count" }));
    }

    [Fact]
    public async Task AMixedTile_AddsPropertiesToItsDiscreteLayerOnly()
    {
        await using var world = await VectorTileWorld.SeedAsync(fixture);
        var policy = new LodPolicy(
            LodThresholds.VectorOnly,
            new Dictionary<string, LodThresholds>(StringComparer.Ordinal) { [world.Poles] = new(VectorTileWorld.Zoom + 1, VectorTileWorld.Zoom + 1) });

        var tile = await TileAsync(NewSut(world.OrgA, policy), world.Request(world.Poles, world.Lines) with { Properties = ["status"] });

        tile[world.Poles].Features.Should().OnlyContain(f => !f.Properties.ContainsKey("status"));
        tile[world.Lines].ById(world.LineA).Properties.Should().Contain("status", "ok");
    }

    // ── Grant-scoped callers (XD01-497) ───────────────────────────────────────

    [Fact]
    public async Task AGrantScopedCaller_GetsTheProperties_OnlyOnTheRowsItsGrantsRead()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);
        var sut = NewSut(world.OrgA, grants: new FixedReadGrants(new FeatureReadGrant(world.OrgB, ["s1"])));

        var tile = await TileAsync(sut, world.Request() with { Properties = [GrantReadWorld.ScopeKey, "zone"] });

        var poles = tile[world.Poles];
        poles.Ids.Should().BeEquivalentTo([.. world.OwnAndShared, world.BS1], "the properties never widen what the grants read");
        poles.ById(world.BS1).Properties.Should().Contain(GrantReadWorld.ScopeKey, "s1");
        poles.ById(world.OwnAS1).Properties.Should().Contain(GrantReadWorld.ScopeKey, "s1");
        poles.ById(world.OwnA).Properties.Should().NotContainKey(GrantReadWorld.ScopeKey);
        poles.Features.Should().NotContain(f => f.Properties.ContainsKey("zone"),
            "B's feature carrying 'zone' is out of the grant's scope, so nothing of it is in the tile");
    }

    [Fact]
    public async Task AGrantScopedCaller_WithoutProperties_GetsTheSameTileAsBefore()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);
        var sut = NewSut(world.OrgA, grants: new FixedReadGrants(new FeatureReadGrant(world.OrgB, ["s1"])));

        var plain = await BytesAsync(sut, world.Request());
        var none = await BytesAsync(sut, world.Request() with { Properties = [] });

        none.Should().Equal(plain);
        MvtTile.Decode(plain)[world.Poles].Features.Should().OnlyContain(
            f => f.Properties.Keys.All(k => TileRequestedProperties.IsReserved(k)), "the type has no layer rule");
    }
}
