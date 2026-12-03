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
/// XD01-497 — <see cref="PostgresAssetRenderQuery"/> (raster tiles, WMS <c>GetMap</c> and <c>GetFeatureInfo</c>) with the
/// request's <see cref="IFeatureReadGrants"/>, against the collection's migrated PostGIS instance
/// (<see cref="GrantReadWorld"/>): the same widening as the vector tiles — the granted organization whole, or only its
/// features whose indexed <c>scopeId</c> is one of the grant's scopes (the EF translation of that predicate), never one
/// organization's scope applied to another's — in both <see cref="IAssetRenderQuery.GetRenderableAsync"/> and
/// <see cref="IAssetRenderQuery.GetFeatureInfoAsync"/>.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class PostgresAssetRenderQueryGrantTests(PostgresContainerFixture fixture)
{
    private PostgresAssetRenderQuery NewSut(GrantReadWorld world, Guid? organization, IFeatureReadGrants? grants) =>
        new(
            fixture.CreateOptions(),
            organization is { } id ? new FakeTenantContext(id) : null,
            world.Styling,
            TimeProvider.System,
            grants);

    private static async Task<string[]> RenderedIdsAsync(PostgresAssetRenderQuery sut, GrantReadWorld world) =>
        [.. (await sut.GetRenderableAsync(world.Whole, new RenderQueryOptions(), CancellationToken.None)).Select(f => f.Id)];

    private static async Task<string[]> InfoIdsAsync(PostgresAssetRenderQuery sut, GrantReadWorld world) =>
        [.. (await sut.GetFeatureInfoAsync(world.Whole, 100, CancellationToken.None)).Select(f => f.Id)];

    /// <summary>Both reads of <paramref name="sut"/> over the world's box: the same ids, each in ordinal order.</summary>
    private static async Task<string[]> BothReadAsync(PostgresAssetRenderQuery sut, GrantReadWorld world)
    {
        var rendered = await RenderedIdsAsync(sut, world);
        var info = await InfoIdsAsync(sut, world);

        rendered.Should().BeInAscendingOrder(StringComparer.Ordinal);
        info.Should().Equal(rendered, "GetFeatureInfo reads the same rows as GetMap");
        return rendered;
    }

    private static FeatureReadGrant Unscoped(Guid organization) => new(organization, null);

    private static FeatureReadGrant Scoped(Guid organization, params string[] scopes) => new(organization, scopes);

    // ── No grant ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task WithoutReadGrants_TheCallersAndTheSharedFeaturesOnly()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        (await BothReadAsync(NewSut(world, world.OrgA, grants: null), world)).Should().BeEquivalentTo(world.OwnAndShared);
    }

    [Fact]
    public async Task WithAnEmptyGrantList_Unchanged()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        (await BothReadAsync(NewSut(world, world.OrgA, new FixedReadGrants()), world)).Should().BeEquivalentTo(world.OwnAndShared);
    }

    // ── Unscoped and scoped grants ────────────────────────────────────────────

    [Fact]
    public async Task AnUnscopedGrant_AddsTheGrantedOrganizationsFeaturesWhole_NeverAnotherOrganizations()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        var ids = await BothReadAsync(NewSut(world, world.OrgA, new FixedReadGrants(Unscoped(world.OrgB))), world);

        ids.Should().BeEquivalentTo([.. world.OwnAndShared, .. world.AllOfB]);
    }

    [Fact]
    public async Task AScopedGrant_AddsOnlyTheGrantedOrganizationsFeaturesOfItsScope()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        var ids = await BothReadAsync(NewSut(world, world.OrgA, new FixedReadGrants(Scoped(world.OrgB, "s1"))), world);

        ids.Should().BeEquivalentTo([.. world.OwnAndShared, world.BS1],
            "B's s2 feature, its unscoped one and its feature carrying s1 under another key are out of the grant's scope; C is not granted");
    }

    [Fact]
    public async Task AScopedGrantOfSeveralScopes_AddsTheFeaturesOfEach()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        var ids = await BothReadAsync(NewSut(world, world.OrgA, new FixedReadGrants(Scoped(world.OrgB, "s2", "s1", "s1"))), world);

        ids.Should().BeEquivalentTo([.. world.OwnAndShared, world.BS1, world.BS2]);
    }

    [Fact]
    public async Task AScopeMatchingNoFeature_OrDifferingInCase_AddsNothing()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        var ids = await BothReadAsync(NewSut(world, world.OrgA, new FixedReadGrants(Scoped(world.OrgB, "S1", "nowhere"))), world);

        ids.Should().BeEquivalentTo(world.OwnAndShared);
    }

    [Fact]
    public async Task TwoScopedGrants_NeverMixTheirOrganizationsScopes()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        var ids = await BothReadAsync(
            NewSut(world, world.OrgA, new FixedReadGrants(Scoped(world.OrgB, "s1"), Scoped(world.OrgC, "s2"))), world);

        ids.Should().BeEquivalentTo([.. world.OwnAndShared, world.BS1, world.CS2],
            "B's s2 feature and C's s1 feature each carry a granted scope, but of the other organization's grant");
    }

    [Fact]
    public async Task AScopedAndAnUnscopedGrant_OnTwoOrganizations_EachReadsAsItsOwnGrantSays()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        var ids = await BothReadAsync(
            NewSut(world, world.OrgA, new FixedReadGrants(Unscoped(world.OrgB), Scoped(world.OrgC, "s1"))), world);

        ids.Should().BeEquivalentTo([.. world.OwnAndShared, .. world.AllOfB, world.CS1]);
    }

    // ── Grants that add nothing ───────────────────────────────────────────────

    [Fact]
    public async Task AGrantOnTheCallersOwnOrganization_IsTheSameAsNone_EvenScoped()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        (await BothReadAsync(NewSut(world, world.OrgA, new FixedReadGrants(Unscoped(world.OrgA))), world))
            .Should().BeEquivalentTo(world.OwnAndShared);
        (await BothReadAsync(NewSut(world, world.OrgA, new FixedReadGrants(Scoped(world.OrgA, "s2"))), world))
            .Should().BeEquivalentTo(world.OwnAndShared, "a scoped grant on the caller's own organization never narrows its own features");
    }

    // ── Organization-less callers ─────────────────────────────────────────────

    [Fact]
    public async Task WithoutAnOrganization_AGrantAddsToTheSharedFeatures()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);

        (await BothReadAsync(NewSut(world, organization: null, new FixedReadGrants(Unscoped(world.OrgB))), world))
            .Should().BeEquivalentTo([world.Shared, .. world.AllOfB]);
        (await BothReadAsync(NewSut(world, Guid.Empty, new FixedReadGrants(Scoped(world.OrgC, "s2"))), world))
            .Should().BeEquivalentTo([world.Shared, world.CS2]);
    }

    // ── Filters still apply to granted rows ───────────────────────────────────

    [Fact]
    public async Task GrantedRows_KeepTheAssetTypeFilterAndMaxCount()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);
        var sut = NewSut(world, world.OrgA, new FixedReadGrants(Unscoped(world.OrgB)));
        var all = (string[])[.. world.OwnAndShared, .. world.AllOfB];
        var firstThree = all.Order(StringComparer.Ordinal).Take(3).ToArray();

        var other = await sut.GetRenderableAsync(world.Whole, new RenderQueryOptions { AssetTypeId = Guid.NewGuid().ToString() }, CancellationToken.None);
        var capped = await sut.GetRenderableAsync(world.Whole, new RenderQueryOptions { MaxCount = 3 }, CancellationToken.None);
        var cappedInfo = await sut.GetFeatureInfoAsync(world.Whole, 3, CancellationToken.None);

        other.Should().BeEmpty();
        capped.Select(f => f.Id).Should().Equal(firstThree);
        cappedInfo.Select(f => f.Id).Should().Equal(firstThree);
    }

    // ── Registration ──────────────────────────────────────────────────────────

    [Fact]
    public async Task AddPostgresAssetRenderQuery_HandsTheQueryTheRequestsReadGrants()
    {
        await using var world = await GrantReadWorld.SeedAsync(fixture);
        var services = new ServiceCollection();
        services.AddScoped<ITenantContext>(_ => new FakeTenantContext(world.OrgA));
        services.AddScoped<IFeatureReadGrants>(_ => new FixedReadGrants(Scoped(world.OrgC, "s1")));
        services.AddSingleton<IAssetProvider>(world.Styling);

        services.AddPostgresAssetRenderQuery(fixture.ConnectionString);

        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var sut = scope.ServiceProvider.GetRequiredService<IAssetRenderQuery>().Should().BeOfType<PostgresAssetRenderQuery>().Subject;
        (await BothReadAsync(sut, world)).Should().BeEquivalentTo([.. world.OwnAndShared, world.CS1]);
    }
}
