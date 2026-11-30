using FluentAssertions;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Services;
using Xunit;

namespace GeoAssets.Identity.Tests.Authorization;

/// <summary>
/// XD01-492 — <see cref="CallerOrganization.Resolve"/>: the token's organization claim wins when the identity record names
/// none or the same one, a token and a record naming different organizations resolve to none
/// (<see cref="CallerOrganizationSource.Mismatch"/>), and without a token organization the active user's record decides.
/// </summary>
public sealed class CallerOrganizationTests
{
    private static readonly Guid HomeOrg = new("11111111-1111-1111-1111-111111111492");
    private static readonly Guid Coelba = new("22222222-2222-2222-2222-222222222492");

    private static AppUser User(Guid? organizationId, bool isActive = true) => new()
    {
        ExternalObjectId = "user-492",
        Email = "a@example.com",
        DisplayName = "Ada",
        CreatedAt = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc),
        OrganizationId = organizationId,
        IsActive = isActive,
    };

    [Fact]
    public void TokenOrganization_RecordNamesNone_IsTheTokens()
    {
        CallerOrganization.Resolve(HomeOrg, User(null))
            .Should().Be(new CallerOrganization(HomeOrg, CallerOrganizationSource.Token));
    }

    [Fact]
    public void TokenOrganization_RecordNamesTheSame_IsTheTokens()
    {
        CallerOrganization.Resolve(HomeOrg, User(HomeOrg))
            .Should().Be(new CallerOrganization(HomeOrg, CallerOrganizationSource.Token));
    }

    [Fact]
    public void TokenOrganization_RecordNamesAnother_IsAMismatchWithNoOrganization()
    {
        var organization = CallerOrganization.Resolve(Coelba, User(HomeOrg));

        organization.Source.Should().Be(CallerOrganizationSource.Mismatch);
        organization.OrganizationId.Should().BeNull();
    }

    [Fact]
    public void TokenOrganization_InactiveRecordNamingAnother_IsStillAMismatch()
    {
        // An inactive membership grants nothing, but it still names where the home roles were assigned: a token naming
        // another organization must not move them there.
        CallerOrganization.Resolve(Coelba, User(HomeOrg, isActive: false))
            .Should().Be(new CallerOrganization(null, CallerOrganizationSource.Mismatch));
    }

    [Fact]
    public void TokenOrganization_NoIdentityRecord_IsTheTokens()
    {
        CallerOrganization.Resolve(HomeOrg, user: null)
            .Should().Be(new CallerOrganization(HomeOrg, CallerOrganizationSource.Token));
    }

    [Fact]
    public void TokenOrganization_InactiveRecordNamingTheSame_IsTheTokens()
    {
        // The token's claim does not depend on the membership being active.
        CallerOrganization.Resolve(HomeOrg, User(HomeOrg, isActive: false))
            .Should().Be(new CallerOrganization(HomeOrg, CallerOrganizationSource.Token));
    }

    [Fact]
    public void TokenOrganization_RecordNamesGuidEmpty_CountsAsNoneAndIsTheTokens()
    {
        CallerOrganization.Resolve(HomeOrg, User(Guid.Empty))
            .Should().Be(new CallerOrganization(HomeOrg, CallerOrganizationSource.Token));
    }

    [Fact]
    public void NoTokenOrganization_ActiveMember_IsTheMembership()
    {
        CallerOrganization.Resolve(Guid.Empty, User(HomeOrg))
            .Should().Be(new CallerOrganization(HomeOrg, CallerOrganizationSource.Membership));
    }

    [Fact]
    public void NoTokenOrganization_InactiveMember_IsNone()
    {
        CallerOrganization.Resolve(Guid.Empty, User(HomeOrg, isActive: false))
            .Should().BeSameAs(CallerOrganization.None);
    }

    [Fact]
    public void NoTokenOrganization_RecordNamesNone_IsNone()
    {
        CallerOrganization.Resolve(Guid.Empty, User(null)).Should().BeSameAs(CallerOrganization.None);
    }

    [Fact]
    public void NoTokenOrganization_RecordNamesGuidEmpty_IsNone()
    {
        CallerOrganization.Resolve(Guid.Empty, User(Guid.Empty)).Should().BeSameAs(CallerOrganization.None);
    }

    [Fact]
    public void NoTokenOrganization_NoIdentityRecord_IsNone()
    {
        CallerOrganization.Resolve(Guid.Empty, user: null).Should().BeSameAs(CallerOrganization.None);
    }

    [Fact]
    public void None_HasNoOrganizationAndSourceNone()
    {
        CallerOrganization.None.OrganizationId.Should().BeNull();
        CallerOrganization.None.Source.Should().Be(CallerOrganizationSource.None);
    }
}
