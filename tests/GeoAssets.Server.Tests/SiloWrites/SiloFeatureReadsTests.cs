using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Rendering;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Repositories;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Server.Tests.Tiles;
using Xunit;

namespace GeoAssets.Server.Tests.SiloWrites;

/// <summary>
/// XD01-497 — <see cref="SiloFeatureReads"/> over fakes: the owning organization's members add nothing (and are never
/// looked up); a contractor's grant listing <c>features:read</c> is one read grant on the silo, its scopes sorted
/// ordinally; <see cref="SiloFeatureReads.FindAsync"/> and <see cref="SiloFeatureReads.InViewportAsync"/> answer only the
/// silo's features the scope covers, never loading the catalog without access; and the decision is taken once per
/// instance (one request).
/// </summary>
public sealed class SiloFeatureReadsTests
{
    private const string Read = "features:read";

    private static readonly Guid Silo = Guid.Parse("5110f00d-0000-4000-8000-000000000497");
    private static readonly Guid Contractor = Guid.Parse("c0c0c0c0-0000-4000-8000-000000000497");
    private static readonly Guid Neighbour = Guid.Parse("ae1b0000-0000-4000-8000-000000000497");
    private static readonly ViewportQuery Everywhere = new(new BoundingBox(-180, -90, 180, 90), null);

    private sealed class Tenant(Guid organizationId) : ITenantContext
    {
        public Guid CurrentOrganizationId { get; } = organizationId;
    }

    private sealed class Caller(Guid? organizationId, params string[] home) : IGeoAuthorizationService
    {
        public int Lookups { get; private set; }

        public Task<bool> IsInRoleAsync(string roleName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> HasClaimAsync(string claimType, string? claimValue = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> EvaluatePolicyAsync(string policyName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> EvaluatePolicyAsync(AppPolicy policy, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<bool> HasPermissionAsync(string permissionCode, CancellationToken ct = default)
        {
            Lookups++;
            return Task.FromResult(home.Contains(permissionCode, StringComparer.Ordinal));
        }

        public Task<AuthorizationContext> GetAuthorizationContextAsync(CancellationToken ct = default)
        {
            Lookups++;
            var user = new AppUser
            {
                Id = Guid.NewGuid(),
                Email = "u@test",
                DisplayName = "U",
                CreatedAt = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc),
                OrganizationId = organizationId,
            };
            return Task.FromResult(new AuthorizationContext
            {
                User = user,
                Roles = [],
                Claims = [],
                Permissions = home,
                Organization = CallerOrganization.Resolve(Guid.Empty, user),
            });
        }
    }

    private sealed class GrantStore(params OrganizationGrant[] grants) : IOrganizationGrantRepository
    {
        public int Lookups { get; private set; }

        public Task<IReadOnlyList<OrganizationGrant>> GetActiveGrantsAsync(Guid granteeOrganizationId, Guid resourceOrganizationId, CancellationToken ct = default)
        {
            Lookups++;
            return Task.FromResult<IReadOnlyList<OrganizationGrant>>(
                [.. grants.Where(g => g.IsActive && g.GranteeOrganizationId == granteeOrganizationId && g.ResourceOrganizationId == resourceOrganizationId)]);
        }

        public Task<OrganizationGrant?> GetByIdAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<OrganizationGrant>> GetAllAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<OrganizationGrant?> FindActiveGrantByKeyAsync(OrganizationGrantKey key, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<OrganizationGrant>> GetActiveGrantsForGranteeAsync(Guid granteeOrganizationId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddAsync(OrganizationGrant grant, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateAsync(OrganizationGrant grant, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveChangesAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<OrganizationGrantSyncEntry>> GetSyncBatchAsync(long afterSequence, int take, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed record Harness(SiloFeatureReads Sut, Caller Caller, GrantStore Grants, CountingCatalogFactory Catalogs);

    private static OrganizationGrant Grant(Guid grantee, Guid resourceOrganization, string? scopeId, params string[] actions) => new()
    {
        GranteeOrganizationId = grantee,
        ResourceOrganizationId = resourceOrganization,
        ResourceType = nameof(GeoFeature),
        ScopeId = scopeId,
        AllowedActions = [.. actions],
        GrantedBy = "xd01-497-test",
        GrantedAt = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc),
        IsActive = true,
    };

    private static GeoFeature Feature(string id, Guid organization, string? scopeId = null)
    {
        var feature = new GeoFeature
        {
            Id = id,
            Geometry = new GeoPoint(-38.5, -12.9),
            Properties = new GeoFeatureProperties { Name = id, OrganizationId = organization },
        };
        if (scopeId is not null) feature.Properties.CustomAttributes["scopeId"] = scopeId;
        return feature;
    }

    /// <summary>
    /// A <see cref="SiloFeatureReads"/> of a caller of <paramref name="organization"/> holding <c>features:read</c> at home,
    /// over a silo catalog of features <c>s1</c>, <c>s2</c>, <c>none</c> (no scope) and <c>foreign</c> (another
    /// organization's, scope <c>s1</c>).
    /// </summary>
    private static Harness Of(Guid organization, ITenantContext? tenant, params OrganizationGrant[] grants)
    {
        var catalog = new TestAssetProvider();
        catalog.AddRange([Feature("s1", Silo, "s1"), Feature("s2", Silo, "s2"), Feature("none", Silo), Feature("foreign", Neighbour, "s1")]);
        var caller = new Caller(organization, Read);
        var store = new GrantStore(grants);
        var catalogs = new CountingCatalogFactory(catalog);
        var sut = new SiloFeatureReads(new SiloTenancy(Silo), new OrganizationResourceAccess(caller, store), catalogs, tenant);
        return new Harness(sut, caller, store, catalogs);
    }

    private static async Task<string[]> InViewportIdsAsync(SiloFeatureReads sut) =>
        [.. (await sut.InViewportAsync(Everywhere, 100, CancellationToken.None)).Select(f => f.Id).Order(StringComparer.Ordinal)];

    // ── The owning organization's members ─────────────────────────────────────

    [Fact]
    public async Task AMemberOfTheSilo_AddsNothing_WithoutAnyLookup()
    {
        var h = Of(Silo, new Tenant(Silo));

        (await h.Sut.ScopeAsync(CancellationToken.None)).Should().BeSameAs(OrganizationResourceScope.None);
        (await h.Sut.GetAsync(CancellationToken.None)).Should().BeEmpty();
        (await h.Sut.FindAsync("s1", CancellationToken.None)).Should().BeNull("a member reads the feature from its own catalog");
        (await InViewportIdsAsync(h.Sut)).Should().BeEmpty();

        h.Caller.Lookups.Should().Be(0);
        h.Grants.Lookups.Should().Be(0);
        h.Catalogs.Warmed.Should().Be(0);
    }

    // ── Contractors ───────────────────────────────────────────────────────────

    [Fact]
    public async Task AnUnscopedGrant_IsOneUnscopedReadGrantOnTheSilo_ReachingEveryOneOfItsFeatures()
    {
        var h = Of(Contractor, new Tenant(Contractor), Grant(Contractor, Silo, null, Read));

        (await h.Sut.GetAsync(CancellationToken.None)).Should().Equal(new FeatureReadGrant(Silo, null));
        (await h.Sut.FindAsync("s2", CancellationToken.None))!.Id.Should().Be("s2");
        (await h.Sut.FindAsync("none", CancellationToken.None))!.Id.Should().Be("none");
        (await h.Sut.FindAsync("foreign", CancellationToken.None)).Should().BeNull("only the silo's own features are reached");
        (await h.Sut.FindAsync("missing", CancellationToken.None)).Should().BeNull();
        (await InViewportIdsAsync(h.Sut)).Should().Equal("none", "s1", "s2");
    }

    [Fact]
    public async Task ScopedGrants_AreOneReadGrantOfTheirScopesSortedOrdinally_ReachingOnlyThoseScopes()
    {
        var h = Of(Contractor, new Tenant(Contractor), Grant(Contractor, Silo, "s2", Read), Grant(Contractor, Silo, "s1", Read));

        var grant = (await h.Sut.GetAsync(CancellationToken.None)).Should().ContainSingle().Subject;
        grant.OrganizationId.Should().Be(Silo);
        grant.ScopeIds.Should().Equal("s1", "s2");
        (await h.Sut.FindAsync("s1", CancellationToken.None)).Should().NotBeNull();
        (await h.Sut.FindAsync("none", CancellationToken.None)).Should().BeNull("an unscoped feature is out of every scope");
        (await InViewportIdsAsync(h.Sut)).Should().Equal("s1", "s2");
    }

    [Fact]
    public async Task AScopedGrant_LeavesOutTheOtherScopes()
    {
        var h = Of(Contractor, new Tenant(Contractor), Grant(Contractor, Silo, "s1", Read));

        (await h.Sut.GetAsync(CancellationToken.None)).Should().ContainSingle().Which.ScopeIds.Should().Equal("s1");
        (await h.Sut.FindAsync("s2", CancellationToken.None)).Should().BeNull();
        (await InViewportIdsAsync(h.Sut)).Should().Equal("s1");
    }

    public static TheoryData<string, OrganizationGrant[]> NoAccess => new()
    {
        { "no grant", [] },
        { "a grant not listing features:read", [Grant(Contractor, Silo, null, "features:edit")] },
        { "a grant from another organization", [Grant(Contractor, Neighbour, null, Read)] },
        { "an inactive grant", [InactiveGrant()] },
    };

    [Theory]
    [MemberData(nameof(NoAccess))]
    public async Task WithoutAQualifyingGrant_NothingIsAdded_AndTheCatalogIsNeverLoaded(string because, OrganizationGrant[] grants)
    {
        var h = Of(Contractor, new Tenant(Contractor), grants);

        (await h.Sut.GetAsync(CancellationToken.None)).Should().BeEmpty(because);
        (await h.Sut.FindAsync("s1", CancellationToken.None)).Should().BeNull(because);
        (await InViewportIdsAsync(h.Sut)).Should().BeEmpty(because);
        h.Catalogs.Warmed.Should().Be(0, because);
    }

    [Fact]
    public async Task WithoutATenantContext_TheGrantStillDecides()
    {
        var h = Of(Contractor, tenant: null, Grant(Contractor, Silo, null, Read));

        (await h.Sut.GetAsync(CancellationToken.None)).Should().Equal(new FeatureReadGrant(Silo, null));
    }

    // ── Once per request ──────────────────────────────────────────────────────

    [Fact]
    public async Task TheDecision_IsTakenOncePerInstance()
    {
        var h = Of(Contractor, new Tenant(Contractor), Grant(Contractor, Silo, "s1", Read));

        var first = await h.Sut.ScopeAsync(CancellationToken.None);
        await h.Sut.GetAsync(CancellationToken.None);
        await h.Sut.FindAsync("s1", CancellationToken.None);
        await h.Sut.InViewportAsync(Everywhere, 10, CancellationToken.None);
        var last = await h.Sut.ScopeAsync(CancellationToken.None);

        last.Should().BeSameAs(first);
        h.Grants.Lookups.Should().Be(1);
    }

    private static OrganizationGrant InactiveGrant()
    {
        var grant = Grant(Contractor, Silo, null, Read);
        grant.IsActive = false;
        return grant;
    }
}
