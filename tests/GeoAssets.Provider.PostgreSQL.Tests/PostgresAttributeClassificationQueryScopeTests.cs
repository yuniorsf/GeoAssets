using FluentAssertions;
using GeoAssets.Core.Classification;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Provider.PostgreSQL.Repositories;
using GeoAssets.Provider.PostgreSQL.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// XD01-502 — what <see cref="PostgresAttributeClassificationQuery"/> counts, scoped like the map's reads
/// (<see cref="PostgresVectorTileSource"/>): the caller's organization and the shared features, never another
/// organization's; an organization-less caller the shared ones only; the request's <see cref="IFeatureReadGrants"/> add a
/// granted organization's features whole (no scopes) or only those whose indexed <c>scopeId</c> is granted, never mixing
/// two grants' scopes. Another organization's non-numeric values never refuse a numeric classification. And
/// <see cref="PostgresAttributeClassificationServiceExtensions.AddPostgresAttributeClassificationQuery"/> registers the
/// port per request with the request's tenant and grants.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class PostgresAttributeClassificationQueryScopeTests(PostgresContainerFixture fixture)
{
    private const string Owner = "owner";
    private const string ScopeKey = ClassificationWorld.ScopeKey;

    private PostgresAttributeClassificationQuery NewSut(Guid? organization, IFeatureReadGrants? grants = null) =>
        new(fixture.CreateOptions(), organization is { } id ? new FakeTenantContext(id) : null, TimeProvider.System, grants);

    private static FeatureReadGrant Unscoped(Guid organization) => new(organization, null);

    private static FeatureReadGrant Scoped(Guid organization, params string[] scopes) => new(organization, scopes);

    /// <summary>
    /// Each feature's <see cref="Owner"/> names it: <c>a</c>, <c>a-s1</c>, <c>shared</c>, <c>b-s1</c>, <c>b-s2</c>,
    /// <c>b-none</c>, <c>b-zone</c> (<c>s1</c> under another key), <c>c-s1</c>, <c>c-s2</c>.
    /// </summary>
    private Task<ClassificationWorld> SeedAsync()
    {
        var world = new ClassificationWorld(fixture);
        return world
            .Add(world.OrgA, (Owner, "a"))
            .Add(world.OrgA, (Owner, "a-s1"), (ScopeKey, "s1"))
            .Add(Guid.Empty, (Owner, "shared"))
            .Add(world.OrgB, (Owner, "b-s1"), (ScopeKey, "s1"))
            .Add(world.OrgB, (Owner, "b-s2"), (ScopeKey, "s2"))
            .Add(world.OrgB, (Owner, "b-none"))
            .Add(world.OrgB, (Owner, "b-zone"), ("zone", "s1"))
            .Add(world.OrgC, (Owner, "c-s1"), (ScopeKey, "s1"))
            .Add(world.OrgC, (Owner, "c-s2"), (ScopeKey, "s2"))
            .WriteAsync();
    }

    private static async Task<IReadOnlyList<string>> OwnersAsync(IAttributeClassificationQuery sut, ClassificationWorld world)
    {
        var result = await sut.ClassifyAsync(
            world.AssetTypeId, new AttributeClassificationRequest(Owner, AttributeClassificationMethod.UniqueValues), CancellationToken.None);
        result.TotalCount.Should().Be(result.Classes.Sum(c => c.Count));
        return [.. result.Classes.Select(c => c.Value!)];
    }

    // ── Organization ──────────────────────────────────────────────────────────

    [Fact]
    public async Task ACaller_CountsItsOrganizationsAndTheSharedFeatures_NeverAnotherOrganizations()
    {
        await using var world = await SeedAsync();

        (await OwnersAsync(NewSut(world.OrgA), world)).Should().BeEquivalentTo(["a", "a-s1", "shared"]);
        (await OwnersAsync(NewSut(world.OrgB), world)).Should().BeEquivalentTo(["b-s1", "b-s2", "b-none", "b-zone", "shared"]);
    }

    [Fact]
    public async Task AnOrganizationLessCaller_CountsTheSharedFeaturesOnly()
    {
        await using var world = await SeedAsync();

        (await OwnersAsync(NewSut(organization: null), world)).Should().Equal("shared");
        (await OwnersAsync(NewSut(Guid.Empty), world)).Should().Equal("shared");
    }

    [Fact]
    public async Task AnotherOrganizationsValuesThatAreNotNumbers_NeverRefuseTheCallersNumericClassification()
    {
        await using var world = new ClassificationWorld(fixture);
        await world
            .AddValues(world.OrgA, "height", "1", "3")
            .AddValues(Guid.Empty, "height", "5")
            .AddValues(world.OrgB, "height", "tall", "1e999")
            .WriteAsync();

        var result = await NewSut(world.OrgA).ClassifyAsync(
            world.AssetTypeId, new AttributeClassificationRequest("height", AttributeClassificationMethod.EqualInterval, 2), CancellationToken.None);

        result.TotalCount.Should().Be(3);
        result.Classes.Should().Equal(AttributeClass.Range(1, 3, 1), AttributeClass.Range(3, 5, 2));

        var granted = () => NewSut(world.OrgA, new FixedReadGrants(Unscoped(world.OrgB))).ClassifyAsync(
            world.AssetTypeId, new AttributeClassificationRequest("height", AttributeClassificationMethod.EqualInterval, 2), CancellationToken.None);
        (await granted.Should().ThrowAsync<NonNumericAttributeException>()).Which.NonNumericCount.Should().Be(2,
            "a grant on B brings B's values into the classification");
    }

    // ── Read grants ───────────────────────────────────────────────────────────

    [Fact]
    public async Task AnEmptyGrantList_ChangesNothing_AndTheGrantsAreReadOnce()
    {
        await using var world = await SeedAsync();
        var grants = new FixedReadGrants();

        (await OwnersAsync(NewSut(world.OrgA, grants), world)).Should().BeEquivalentTo(["a", "a-s1", "shared"]);
        grants.Reads.Should().Be(1);
    }

    [Fact]
    public async Task AnUnscopedGrant_AddsTheGrantedOrganizationsFeaturesWhole()
    {
        await using var world = await SeedAsync();

        (await OwnersAsync(NewSut(world.OrgA, new FixedReadGrants(Unscoped(world.OrgB))), world))
            .Should().BeEquivalentTo(["a", "a-s1", "shared", "b-s1", "b-s2", "b-none", "b-zone"]);
    }

    [Fact]
    public async Task AScopedGrant_AddsOnlyTheFeaturesOfItsScopes()
    {
        await using var world = await SeedAsync();

        (await OwnersAsync(NewSut(world.OrgA, new FixedReadGrants(Scoped(world.OrgB, "s1"))), world))
            .Should().BeEquivalentTo(["a", "a-s1", "shared", "b-s1"], "b-zone carries s1 under another key");
        (await OwnersAsync(NewSut(world.OrgA, new FixedReadGrants(Scoped(world.OrgB, "s1", "s2"))), world))
            .Should().BeEquivalentTo(["a", "a-s1", "shared", "b-s1", "b-s2"]);
    }

    [Fact]
    public async Task TwoScopedGrants_NeverMixTheirOrganizationsScopes()
    {
        await using var world = await SeedAsync();

        (await OwnersAsync(NewSut(world.OrgA, new FixedReadGrants(Scoped(world.OrgB, "s1"), Scoped(world.OrgC, "s2"))), world))
            .Should().BeEquivalentTo(["a", "a-s1", "shared", "b-s1", "c-s2"]);
    }

    [Fact]
    public async Task AScopedGrantOnTheCallersOwnOrganization_NeverNarrowsIt()
    {
        await using var world = await SeedAsync();

        (await OwnersAsync(NewSut(world.OrgA, new FixedReadGrants(Scoped(world.OrgA, "s2"))), world))
            .Should().BeEquivalentTo(["a", "a-s1", "shared"]);
    }

    [Fact]
    public async Task WithoutAnOrganization_AGrantAddsToTheSharedFeatures()
    {
        await using var world = await SeedAsync();

        (await OwnersAsync(NewSut(organization: null, new FixedReadGrants(Scoped(world.OrgC, "s1"))), world))
            .Should().BeEquivalentTo(["shared", "c-s1"]);
    }

    // ── Registration ──────────────────────────────────────────────────────────

    [Fact]
    public async Task AddPostgresAttributeClassificationQuery_RegistersTheQueryPerRequest_WithTheRequestsTenantAndGrants()
    {
        await using var world = await SeedAsync();
        var services = new ServiceCollection();
        services.AddScoped<IAttributeClassificationQuery>(_ => throw new InvalidOperationException("replaced"));
        services.AddScoped<ITenantContext>(_ => new FakeTenantContext(world.OrgA));
        services.AddScoped<IFeatureReadGrants>(_ => new FixedReadGrants(Scoped(world.OrgC, "s2")));

        services.AddPostgresAttributeClassificationQuery(fixture.ConnectionString);

        services.Where(d => d.ServiceType == typeof(IAttributeClassificationQuery)).Should().ContainSingle()
            .Which.Lifetime.Should().Be(ServiceLifetime.Scoped);
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var sut = scope.ServiceProvider.GetRequiredService<IAttributeClassificationQuery>();
        sut.Should().BeOfType<PostgresAttributeClassificationQuery>();
        (await OwnersAsync(sut, world)).Should().BeEquivalentTo(["a", "a-s1", "shared", "c-s2"]);
    }

    [Fact]
    public async Task AddPostgresAttributeClassificationQuery_WithoutATenant_ReadsTheSharedFeatures()
    {
        await using var world = await SeedAsync();
        var services = new ServiceCollection().AddPostgresAttributeClassificationQuery(fixture.ConnectionString);

        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        (await OwnersAsync(scope.ServiceProvider.GetRequiredService<IAttributeClassificationQuery>(), world)).Should().Equal("shared");
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void AddPostgresAttributeClassificationQuery_WithABlankConnectionString_Throws(string connectionString)
    {
        var act = () => new ServiceCollection().AddPostgresAttributeClassificationQuery(connectionString);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void AddPostgresAttributeClassificationQuery_WithoutServices_Throws()
    {
        var act = () => PostgresAttributeClassificationServiceExtensions.AddPostgresAttributeClassificationQuery(null!, fixture.ConnectionString);

        act.Should().Throw<ArgumentNullException>();
    }
}
