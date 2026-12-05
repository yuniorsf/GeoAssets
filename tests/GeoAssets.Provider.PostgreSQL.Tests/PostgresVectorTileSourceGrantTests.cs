using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Rendering;
using GeoAssets.Provider.PostgreSQL.Repositories;
using GeoAssets.Provider.PostgreSQL.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// XD01-497 — <see cref="PostgresVectorTileSource"/> with the request's <see cref="IFeatureReadGrants"/>, against the
/// collection's migrated PostGIS instance (<see cref="GrantReadWorld"/>): a grant without scopes adds the granted
/// organization's features whole, a scoped one only those whose indexed <c>scopeId</c> is one of its scopes, several grants
/// never mix their organizations' scopes, a grant on the caller's own organization adds nothing, the aggregate tier counts
/// what the grants add, and an organization-less caller reads the shared features plus the granted ones.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class PostgresVectorTileSourceGrantTests(PostgresContainerFixture fixture)
{
    private PostgresVectorTileSource NewSut(Guid? organization, IFeatureReadGrants? grants, ILodPolicy? policy = null) =>
        new(fixture.CreateOptions(), organization is { } id ? new FakeTenantContext(id) : null, policy, TimeProvider.System, budget: null, grants);

    private static async Task<IReadOnlyList<string>> IdsAsync(PostgresVectorTileSource sut, GrantReadWorld world)
    {
        var payload = await sut.GetVectorTileAsync(world.Request(), CancellationToken.None);
        if (payload.IsEmpty) return [];

        var tile = MvtTile.Decode(payload.Content);
        return tile.LayerNames.Contains(world.Poles, StringComparer.Ordinal) ? [.. tile[world.Poles].Ids] : [];
    }

    private static FeatureReadGrant Unscoped(Guid organization) => new(organization, null);

    private static FeatureReadGrant Scoped(Guid organization, params string[] scopes) => new(organization, scopes);

    // ── No grant ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task WithoutReadGrants_ATileHoldsTheCallersAndTheSharedFeaturesOnly()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        (await IdsAsync(NewSut(world.OrgA, grants: null), world)).Should().BeEquivalentTo(world.OwnAndShared);
    }

    [Fact]
    public async Task WithAnEmptyGrantList_ATileIsUnchanged_AndTheGrantsAreReadOnce()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);
        var grants = new FixedReadGrants();

        (await IdsAsync(NewSut(world.OrgA, grants), world)).Should().BeEquivalentTo(world.OwnAndShared);
        grants.Reads.Should().Be(1);
    }

    // ── Unscoped and scoped grants ────────────────────────────────────────────

    [Fact]
    public async Task AnUnscopedGrant_AddsTheGrantedOrganizationsFeaturesWhole_NeverAnotherOrganizations()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        var ids = await IdsAsync(NewSut(world.OrgA, new FixedReadGrants(Unscoped(world.OrgB))), world);

        ids.Should().BeEquivalentTo([.. world.OwnAndShared, .. world.AllOfB]);
        ids.Should().NotContain([world.CS1, world.CS2, world.CUnscoped]);
    }

    [Fact]
    public async Task AScopedGrant_AddsOnlyTheGrantedOrganizationsFeaturesOfItsScope()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        var ids = await IdsAsync(NewSut(world.OrgA, new FixedReadGrants(Scoped(world.OrgB, "s1"))), world);

        ids.Should().BeEquivalentTo([.. world.OwnAndShared, world.BS1],
            "B's s2 feature, its unscoped one and its feature carrying s1 under another key are out of the grant's scope; C is not granted");
    }

    [Fact]
    public async Task AScopedGrantOfSeveralScopes_AddsTheFeaturesOfEach()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        var ids = await IdsAsync(NewSut(world.OrgA, new FixedReadGrants(Scoped(world.OrgB, "s2", "s1", "s1"))), world);

        ids.Should().BeEquivalentTo([.. world.OwnAndShared, world.BS1, world.BS2]);
    }

    [Fact]
    public async Task AScopeMatchingNoFeature_OrDifferingInCase_AddsNothing()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        var ids = await IdsAsync(NewSut(world.OrgA, new FixedReadGrants(Scoped(world.OrgB, "S1", "nowhere"))), world);

        ids.Should().BeEquivalentTo(world.OwnAndShared);
    }

    [Fact]
    public async Task TwoScopedGrants_NeverMixTheirOrganizationsScopes()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        var ids = await IdsAsync(NewSut(world.OrgA, new FixedReadGrants(Scoped(world.OrgB, "s1"), Scoped(world.OrgC, "s2"))), world);

        ids.Should().BeEquivalentTo([.. world.OwnAndShared, world.BS1, world.CS2],
            "B's s2 feature and C's s1 feature each carry a granted scope, but of the other organization's grant");
    }

    [Fact]
    public async Task AScopedAndAnUnscopedGrant_OnTwoOrganizations_EachReadsAsItsOwnGrantSays()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        var ids = await IdsAsync(NewSut(world.OrgA, new FixedReadGrants(Unscoped(world.OrgB), Scoped(world.OrgC, "s1"))), world);

        ids.Should().BeEquivalentTo([.. world.OwnAndShared, .. world.AllOfB, world.CS1]);
    }

    // ── Grants that add nothing ───────────────────────────────────────────────

    [Fact]
    public async Task AGrantOnTheCallersOwnOrganization_IsTheSameAsNone_EvenScoped()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        (await IdsAsync(NewSut(world.OrgA, new FixedReadGrants(Unscoped(world.OrgA))), world)).Should().BeEquivalentTo(world.OwnAndShared);
        (await IdsAsync(NewSut(world.OrgA, new FixedReadGrants(Scoped(world.OrgA, "s2"))), world)).Should().BeEquivalentTo(
            world.OwnAndShared, "a scoped grant on the caller's own organization never narrows its own features");
    }

    [Fact]
    public async Task AGrantOnTheSharedOwner_AddsNothing()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        (await IdsAsync(NewSut(world.OrgA, new FixedReadGrants(Scoped(Guid.Empty, "s1"))), world)).Should().BeEquivalentTo(world.OwnAndShared);
    }

    // ── Organization-less callers ─────────────────────────────────────────────

    [Fact]
    public async Task WithoutAnOrganization_AGrantAddsToTheSharedFeatures()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        (await IdsAsync(NewSut(organization: null, new FixedReadGrants(Unscoped(world.OrgB))), world))
            .Should().BeEquivalentTo([world.Shared, .. world.AllOfB]);
        (await IdsAsync(NewSut(Guid.Empty, new FixedReadGrants(Scoped(world.OrgC, "s2"))), world))
            .Should().BeEquivalentTo([world.Shared, world.CS2]);
    }

    // ── Aggregate tier ────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false, 7)]
    [InlineData(true, 4)]
    public async Task AnAggregateLayer_CountsWhatTheGrantsAdd(bool scoped, long expected)
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);
        var policy = new LodPolicy(
            LodThresholds.VectorOnly,
            new Dictionary<string, LodThresholds>(StringComparer.Ordinal) { [world.Poles] = new(GrantReadWorld.Zoom + 1, GrantReadWorld.Zoom + 1) });
        var grant = scoped ? Scoped(world.OrgB, "s1") : Unscoped(world.OrgB);

        var payload = await NewSut(world.OrgA, new FixedReadGrants(grant), policy).GetVectorTileAsync(world.Request(), CancellationToken.None);

        var cells = MvtTile.Decode(payload.Content)[world.Poles].Features;
        cells.Should().OnlyContain(f => f.Properties.ContainsKey("count"));
        cells.Sum(f => Convert.ToInt64(f.Properties["count"], System.Globalization.CultureInfo.InvariantCulture))
            .Should().Be(expected, "A's two features, the shared one and what the grant on B adds (all four, or its s1 one) — never C's");
    }

    [Theory]
    [InlineData("unscoped", 7)]
    [InlineData("scoped", 4)]
    [InlineData("scoped-twice", 4)]
    [InlineData("scoped-then-whole", 7)]
    [InlineData("two-organizations", 5)]
    public async Task AtACellRollupZoom_AnAggregateLayer_CountsWhatTheGrantsAdd_EachFeatureOnce(string grants, long expected)
    {
        // XD01-606: up to CellRollupMaxZoom the cells come from the rollup, and a scoped grant's features from their scopeId
        // rows — a pair listed twice, or an organization also granted whole, never counts a feature twice.
        await using var world = await GrantReadWorld.SeedAsync(fixture);
        var policy = new LodPolicy(
            LodThresholds.VectorOnly,
            new Dictionary<string, LodThresholds>(StringComparer.Ordinal) { [world.Poles] = new(GrantReadWorld.Zoom + 1, GrantReadWorld.Zoom + 1) });
        FeatureReadGrant[] read = grants switch
        {
            "unscoped" => [Unscoped(world.OrgB)],
            "scoped" => [Scoped(world.OrgB, "s1")],
            "scoped-twice" => [Scoped(world.OrgB, "s1"), Scoped(world.OrgB, "s1")],
            "scoped-then-whole" => [Scoped(world.OrgB, "s1"), Unscoped(world.OrgB)],
            _ => [Scoped(world.OrgC, "s1"), Scoped(world.OrgB, "s2")],
        };
        var shift = GrantReadWorld.Zoom - PostgresVectorTileSource.CellRollupMaxZoom;
        var parent = new TileAddress(PostgresVectorTileSource.CellRollupMaxZoom, world.Tile.X >> shift, world.Tile.Y >> shift);

        var payload = await NewSut(world.OrgA, new FixedReadGrants(read), policy)
            .GetVectorTileAsync(new TileRequest(new TileLayerSet("test", [world.Poles]), parent), CancellationToken.None);

        MvtTile.Decode(payload.Content)[world.Poles].Features
            .Sum(f => Convert.ToInt64(f.Properties["count"], System.Globalization.CultureInfo.InvariantCulture))
            .Should().Be(expected, "A's two features, the shared one and what the grants add — never C's unless granted");
    }

    // ── Registration ──────────────────────────────────────────────────────────

    [Fact]
    public async Task AddPostgresVectorTileSource_HandsTheSourceTheRequestsReadGrants()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);
        var services = new ServiceCollection();
        services.AddScoped<ITenantContext>(_ => new FakeTenantContext(world.OrgA));
        services.AddScoped<IFeatureReadGrants>(_ => new FixedReadGrants(Scoped(world.OrgC, "s1")));

        services.AddPostgresVectorTileSource(fixture.ConnectionString);

        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var sut = scope.ServiceProvider.GetRequiredService<IVectorTileSource>().Should().BeOfType<PostgresVectorTileSource>().Subject;
        (await IdsAsync(sut, world)).Should().BeEquivalentTo([.. world.OwnAndShared, world.CS1]);
    }
}
