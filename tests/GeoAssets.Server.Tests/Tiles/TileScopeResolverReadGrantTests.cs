using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Rendering;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Server.Tiles;
using Xunit;

namespace GeoAssets.Server.Tests.Tiles;

/// <summary>
/// XD01-497 — <see cref="TileScopeResolver.ResolveAsync(ITenantContext?, Identity.Authorization.Repositories.IOrganizationGrantRepository?, IFeatureReadGrants?, CancellationToken)"/>:
/// the request's read grants are part of the tile cache scope, so two callers whose reads differ never share a tile.
/// No read grants (none registered, or an empty list) is the three-argument scope; a read grant changes the hash, and
/// unscoped, scoped and differently scoped grants hash apart, whatever order the scopes come in; an organization-less
/// caller's read grants are in its scope too.
/// </summary>
public sealed class TileScopeResolverReadGrantTests
{
    private static readonly Guid Contractor = Guid.Parse("c0c0c0c0-0000-4000-8000-000000000497");
    private static readonly Guid Silo = Guid.Parse("5110f00d-0000-4000-8000-000000000497");
    private static readonly Guid OtherSilo = Guid.Parse("5110f00e-0000-4000-8000-000000000497");

    private sealed class Tenant(Guid organizationId) : ITenantContext
    {
        public Guid CurrentOrganizationId { get; } = organizationId;
    }

    private sealed class Reads(params FeatureReadGrant[] grants) : IFeatureReadGrants
    {
        public int Calls { get; private set; }

        public Task<IReadOnlyList<FeatureReadGrant>> GetAsync(CancellationToken ct)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<FeatureReadGrant>>(grants);
        }
    }

    private static Grants WithAGrantOnTheSilo()
    {
        var grants = new Grants();
        grants.ByGrantee[Contractor] =
        [
            new OrganizationGrant
            {
                GranteeOrganizationId = Contractor,
                ResourceOrganizationId = Silo,
                ResourceType = nameof(GeoFeature),
                AllowedActions = ["features:read"],
                GrantedBy = "xd01-497-test",
                GrantedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            },
        ];
        return grants;
    }

    private static Task<TileCacheScope> ScopeAsync(Guid organization, IFeatureReadGrants? reads, Grants? grants = null) =>
        TileScopeResolver.ResolveAsync(new Tenant(organization), grants ?? WithAGrantOnTheSilo(), reads, CancellationToken.None);

    // ── No read grants ────────────────────────────────────────────────────────

    [Fact]
    public async Task NoReadGrants_IsTheThreeArgumentScope()
    {
        var grants = WithAGrantOnTheSilo();
        var threeArgument = await TileScopeResolver.ResolveAsync(new Tenant(Contractor), grants, CancellationToken.None);

        (await ScopeAsync(Contractor, reads: null, grants)).Should().Be(threeArgument);
        (await ScopeAsync(Contractor, new Reads(), grants)).Should().Be(threeArgument);
    }

    [Fact]
    public async Task NoReadGrants_WithoutAnOrganization_IsTheSharedScope()
    {
        var shared = await TileScopeResolver.ResolveAsync(tenant: null, grants: null, CancellationToken.None);

        (await TileScopeResolver.ResolveAsync(new Tenant(Guid.Empty), WithAGrantOnTheSilo(), new Reads(), CancellationToken.None))
            .Should().Be(shared);
        shared.GrantScopeHash.Should().Be(TileCacheScope.HashGrants([]));
    }

    // ── Read grants in the hash ───────────────────────────────────────────────

    [Fact]
    public async Task AReadGrant_ChangesTheGrantHash_NotTheOrganizationScope()
    {
        var without = await ScopeAsync(Contractor, reads: null);
        var with = await ScopeAsync(Contractor, new Reads(new FeatureReadGrant(Silo, null)));

        with.OrganizationScope.Should().Be(without.OrganizationScope);
        with.GrantScopeHash.Should().NotBe(without.GrantScopeHash);
    }

    [Fact]
    public async Task UnscopedScopedAndDifferentlyScopedReadGrants_HashApart()
    {
        IReadOnlyList<TileCacheScope> scopes =
        [
            await ScopeAsync(Contractor, new Reads(new FeatureReadGrant(Silo, null))),
            await ScopeAsync(Contractor, new Reads(new FeatureReadGrant(Silo, ["s1"]))),
            await ScopeAsync(Contractor, new Reads(new FeatureReadGrant(Silo, ["s2"]))),
            await ScopeAsync(Contractor, new Reads(new FeatureReadGrant(Silo, ["s1", "s2"]))),
            await ScopeAsync(Contractor, new Reads(new FeatureReadGrant(OtherSilo, ["s1"]))),
        ];

        scopes.Select(s => s.GrantScopeHash).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task TheOrderOfAGrantsScopes_DoesNotMatter()
    {
        var ordered = await ScopeAsync(Contractor, new Reads(new FeatureReadGrant(Silo, ["s1", "s2", "s3"])));
        var shuffled = await ScopeAsync(Contractor, new Reads(new FeatureReadGrant(Silo, ["s3", "s1", "s2"])));

        shuffled.Should().Be(ordered);
    }

    [Fact]
    public async Task AScopeIdHoldingTheSeparatorsOrTheWildcard_NeverHashesLikeAnotherGrant()
    {
        var unscoped = await ScopeAsync(Contractor, new Reads(new FeatureReadGrant(Silo, null)));
        var star = await ScopeAsync(Contractor, new Reads(new FeatureReadGrant(Silo, ["*"])));
        var all = await ScopeAsync(Contractor, new Reads(new FeatureReadGrant(Silo, ["all"])));
        var joined = await ScopeAsync(Contractor, new Reads(new FeatureReadGrant(Silo, ["a,b"])));
        var split = await ScopeAsync(Contractor, new Reads(new FeatureReadGrant(Silo, ["a", "b"])));
        var duplicated = await ScopeAsync(Contractor, new Reads(new FeatureReadGrant(Silo, ["a", "b", "a"])));

        new[] { unscoped, star, all, joined, split }.Select(s => s.GrantScopeHash).Should().OnlyHaveUniqueItems();
        duplicated.Should().Be(split);
    }

    [Fact]
    public async Task TheOrderOfTheGrants_DoesNotMatter()
    {
        var first = await ScopeAsync(Contractor, new Reads(new FeatureReadGrant(Silo, null), new FeatureReadGrant(OtherSilo, ["s1"])));
        var second = await ScopeAsync(Contractor, new Reads(new FeatureReadGrant(OtherSilo, ["s1"]), new FeatureReadGrant(Silo, null)));

        second.Should().Be(first);
    }

    [Fact]
    public async Task AnOrganizationLessCaller_KeepsItsReadGrantsInTheScope()
    {
        var without = await TileScopeResolver.ResolveAsync(new Tenant(Guid.Empty), grants: null, reads: null, CancellationToken.None);
        var reads = new Reads(new FeatureReadGrant(Silo, ["s1"]));

        var with = await TileScopeResolver.ResolveAsync(new Tenant(Guid.Empty), grants: null, reads, CancellationToken.None);
        var withoutATenant = await TileScopeResolver.ResolveAsync(tenant: null, grants: null, reads, CancellationToken.None);

        with.OrganizationScope.Should().Be(without.OrganizationScope);
        with.GrantScopeHash.Should().NotBe(without.GrantScopeHash);
        withoutATenant.Should().Be(with);
        reads.Calls.Should().Be(2);
    }

    [Fact]
    public async Task AReadGrantAndTheOrganizationsGrants_AreBothInTheHash()
    {
        var read = new Reads(new FeatureReadGrant(Silo, null));
        var withBoth = await ScopeAsync(Contractor, read, WithAGrantOnTheSilo());
        var readOnly = await ScopeAsync(Contractor, read, new Grants());
        var grantOnly = await ScopeAsync(Contractor, reads: null, WithAGrantOnTheSilo());

        new[] { withBoth.GrantScopeHash, readOnly.GrantScopeHash, grantOnly.GrantScopeHash }.Should().OnlyHaveUniqueItems();
    }
}
