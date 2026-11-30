using FluentAssertions;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Services;
using Xunit;

namespace GeoAssets.Identity.Tests.Authorization;

/// <summary>
/// XD01-492 — <see cref="AuthorizationContext.Organization"/>: a context built without one (a client's, from
/// <c>GET /api/identity/me</c>) falls back to <see cref="AuthorizationContext.User"/>'s organization as before, and one
/// set by the server is the home organization of <see cref="AuthorizationContext.RolesOn"/>/
/// <see cref="AuthorizationContext.PermissionsOn"/> instead of the user record's.
/// </summary>
public sealed class AuthorizationContextOrganizationTests
{
    private static readonly Guid HomeOrg = new("11111111-1111-1111-1111-111111111492");
    private static readonly Guid Coelba = new("22222222-2222-2222-2222-222222222492");

    private static AppUser User(Guid? organizationId) => new()
    {
        ExternalObjectId = "user-492",
        Email = "a@example.com",
        DisplayName = "Ada",
        CreatedAt = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc),
        OrganizationId = organizationId,
    };

    private static Dictionary<Guid, IReadOnlyList<string>> OnCoelba(params string[] values) => new() { [Coelba] = values };

    [Fact]
    public void Unset_FallsBackToTheUsersOrganizationAsMembership()
    {
        var ctx = new AuthorizationContext { User = User(HomeOrg), Roles = ["Supervisor"], Claims = [], Permissions = ["features:edit"] };

        ctx.Organization.Should().Be(new CallerOrganization(HomeOrg, CallerOrganizationSource.Membership));
        ctx.OrganizationId.Should().Be(HomeOrg);
        ctx.RolesOn(HomeOrg).Should().Equal("Supervisor");
        ctx.PermissionsOn(HomeOrg).Should().Equal("features:edit");
    }

    [Fact]
    public void Unset_UserWithoutAnOrganization_IsNone()
    {
        var ctx = new AuthorizationContext { User = User(null), Roles = ["Supervisor"], Claims = [], Permissions = [] };

        ctx.Organization.Should().BeSameAs(CallerOrganization.None);
        ctx.OrganizationId.Should().BeNull();
    }

    [Fact]
    public void Unset_UserWithGuidEmptyOrganization_IsNone()
    {
        var ctx = new AuthorizationContext { User = User(Guid.Empty), Roles = ["Supervisor"], Claims = [], Permissions = ["features:edit"] };

        ctx.Organization.Should().BeSameAs(CallerOrganization.None);
        ctx.OrganizationId.Should().BeNull();
        ctx.RolesOn(Guid.Empty).Should().BeEmpty();
        ctx.PermissionsOn(Guid.Empty).Should().BeEmpty();
    }

    [Fact]
    public void Explicit_OverridesTheUsersOrganization_ForRolesOnAndPermissionsOn()
    {
        var ctx = new AuthorizationContext
        {
            User = User(HomeOrg),
            Roles = ["Supervisor"],
            Claims = [],
            Permissions = ["features:edit"],
            Organization = new CallerOrganization(Coelba, CallerOrganizationSource.Token),
            ScopedRoles = new Dictionary<Guid, IReadOnlyList<string>> { [HomeOrg] = ["Auditor"] },
            ScopedPermissions = new Dictionary<Guid, IReadOnlyList<string>> { [HomeOrg] = ["reports:export"] },
        };

        ctx.OrganizationId.Should().Be(Coelba);
        ctx.RolesOn(Coelba).Should().Equal("Supervisor");
        ctx.PermissionsOn(Coelba).Should().Equal("features:edit");
        ctx.HasPermissionOn(Coelba, "FEATURES:EDIT").Should().BeTrue();
        ctx.RolesOn(HomeOrg).Should().Equal("Auditor");
        ctx.PermissionsOn(HomeOrg).Should().Equal("reports:export");
        ctx.HasPermissionOn(HomeOrg, "features:edit").Should().BeFalse();
    }

    [Fact]
    public void Explicit_TokenOrganizationWithoutARecordOrganization_IsHome()
    {
        var ctx = new AuthorizationContext
        {
            User = User(null),
            Roles = ["Supervisor"],
            Claims = [],
            Permissions = ["features:edit"],
            Organization = new CallerOrganization(Coelba, CallerOrganizationSource.Token),
        };

        ctx.RolesOn(Coelba).Should().Equal("Supervisor");
        ctx.HasPermissionOn(Coelba, "features:edit").Should().BeTrue();
    }

    [Fact]
    public void Explicit_Mismatch_HasNoHomeOrganization_EvenTheRecordedOne()
    {
        var ctx = new AuthorizationContext
        {
            User = User(HomeOrg),
            Roles = ["Supervisor"],
            Claims = [],
            Permissions = ["features:edit"],
            Organization = new CallerOrganization(null, CallerOrganizationSource.Mismatch),
            ScopedRoles = OnCoelba("Contractor C1"),
            ScopedPermissions = OnCoelba("serviceorders:execute"),
        };

        ctx.OrganizationId.Should().BeNull();
        ctx.RolesOn(HomeOrg).Should().BeEmpty();
        ctx.PermissionsOn(HomeOrg).Should().BeEmpty();
        ctx.HasPermissionOn(HomeOrg, "features:edit").Should().BeFalse();
        ctx.RolesOn(Coelba).Should().Equal("Contractor C1");
        ctx.PermissionsOn(Coelba).Should().Equal("serviceorders:execute");
    }
}
