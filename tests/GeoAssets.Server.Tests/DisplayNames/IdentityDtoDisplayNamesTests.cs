using FluentAssertions;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Identity.Directory;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Server.Tests.DisplayNames;

/// <summary>
/// XD01-682: <see cref="IdentityDtoDisplayNames"/> names the identity wire shapes the kernel's routes answer with — grants,
/// scoped-role assignments, users, invitations — through one directory call per response, never one per item.
/// </summary>
public sealed class IdentityDtoDisplayNamesTests
{
    private const string Ada = "a0a0a0a0-0000-4000-8000-000000000682";
    private const string Bob = "b0b0b0b0-0000-4000-8000-000000000682";
    private static readonly Guid Coelba = new("c0c0c0c0-0000-4000-8000-000000000682");
    private static readonly Guid Isp = new("d0d0d0d0-0000-4000-8000-000000000682");
    private static readonly Guid Unknown = new("e0e0e0e0-0000-4000-8000-000000000682");
    private static readonly DateTime At = new(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc);

    private static RecordingDisplayNameDirectory Directory() => new(
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [Ada] = "Ada Lovelace", [Bob] = "Bob Builder" },
        new Dictionary<Guid, string> { [Coelba] = "COELBA", [Isp] = "Fibra Rápida" });

    private static OrganizationGrantDto Grant(Guid grantee, Guid resource, string grantedBy) =>
        new(Guid.NewGuid(), grantee, resource, "ServiceOrder", "2927408", ["serviceorders:view"], null, null, grantedBy, At, true)
        {
            ScopeName = "Salvador",
        };

    [Fact]
    public async Task Grants_AreNamed_ThroughOneDirectoryCall()
    {
        var directory = Directory();
        IReadOnlyList<OrganizationGrantDto> grants =
            [Grant(Isp, Coelba, Ada), Grant(Isp, Coelba, Bob), Grant(Unknown, Coelba, "admin@example.test")];

        var named = await IdentityDtoDisplayNames.WithNamesAsync(grants, directory, CancellationToken.None);

        directory.Requests.Should().ContainSingle();
        directory.Requests[0].OrganizationIds.Should().BeEquivalentTo([Isp, Coelba, Unknown]);
        named[0].GranteeOrganizationName.Should().Be("Fibra Rápida");
        named[0].ResourceOrganizationName.Should().Be("COELBA");
        named[0].GrantedByDisplayName.Should().Be("Ada Lovelace");
        named[0].ScopeName.Should().Be("Salvador", "the stored scope name is kept");
        named[1].GrantedByDisplayName.Should().Be("Bob Builder");
        named[2].GranteeOrganizationName.Should().BeNull();
        named[2].GrantedByDisplayName.Should().BeNull("a granter recorded by email is not a user id");
    }

    [Fact]
    public async Task NoGrants_CallNoDirectory()
    {
        var directory = Directory();

        var named = await IdentityDtoDisplayNames.WithNamesAsync(Array.Empty<OrganizationGrantDto>(), directory, CancellationToken.None);

        named.Should().BeEmpty();
        directory.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task OneGrant_IsNamed()
    {
        var named = await IdentityDtoDisplayNames.WithNamesAsync(Grant(Isp, Coelba, Ada), Directory(), CancellationToken.None);

        named.GranteeOrganizationName.Should().Be("Fibra Rápida");
        named.ResourceOrganizationName.Should().Be("COELBA");
        named.GrantedByDisplayName.Should().Be("Ada Lovelace");
    }

    [Fact]
    public async Task ScopedRoleAssignments_NameTheirAssigner_ThroughOneDirectoryCall()
    {
        var directory = Directory();
        IReadOnlyList<ScopedRoleAssignmentDto> assignments =
        [
            new(Guid.NewGuid(), Guid.NewGuid(), "Tech", "tech@example.test", Isp, "Fibra Rápida", Coelba, "COELBA", Guid.NewGuid(), "Contractor C1", Ada, At),
            new(Guid.NewGuid(), Guid.NewGuid(), "Tech 2", "tech2@example.test", Isp, "Fibra Rápida", Coelba, "COELBA", Guid.NewGuid(), "Contractor C1", null, At),
        ];

        var named = await IdentityDtoDisplayNames.WithNamesAsync(assignments, directory, CancellationToken.None);

        directory.Requests.Should().ContainSingle();
        named[0].AssignedByDisplayName.Should().Be("Ada Lovelace");
        named[1].AssignedByDisplayName.Should().BeNull();
    }

    [Fact]
    public async Task Users_NameTheirOrganization_ThroughOneDirectoryCall()
    {
        var directory = Directory();
        IReadOnlyList<UserSummaryDto> users =
        [
            new(Guid.NewGuid(), "a@example.test", "A", true, Coelba),
            new(Guid.NewGuid(), "b@example.test", "B", true, Isp),
            new(Guid.NewGuid(), "c@example.test", "C", true, Coelba),
            new(Guid.NewGuid(), "d@example.test", "D", true, null),
        ];

        var named = await IdentityDtoDisplayNames.WithNamesAsync(users, directory, CancellationToken.None);

        directory.Requests.Should().ContainSingle().Which.OrganizationIds.Should().BeEquivalentTo([Coelba, Isp]);
        named.Select(u => u.OrganizationName).Should().Equal("COELBA", "Fibra Rápida", "COELBA", null);
    }

    [Fact]
    public async Task AUsersDetail_NamesItsOrganization_AndKeepsItsRoleNames()
    {
        var user = new UserDetailDto(Guid.NewGuid(), "a@example.test", "A", true, Isp, At, null, [Guid.NewGuid()])
        {
            RoleNames = ["Technician"],
        };

        var named = await IdentityDtoDisplayNames.WithNamesAsync(user, Directory(), CancellationToken.None);

        named.OrganizationName.Should().Be("Fibra Rápida");
        named.RoleNames.Should().Equal("Technician");
    }

    [Fact]
    public async Task Invitations_NameTheirInviter_ThroughOneDirectoryCall()
    {
        var directory = Directory();
        IReadOnlyList<PendingInvitationDto> invitations =
        [
            new(Guid.NewGuid(), "new@example.test", "oid-1", Guid.Parse(Ada), At, null, InvitationStatus.Pending),
            new(Guid.NewGuid(), "new2@example.test", "oid-2", Guid.Parse(Ada), At, null, InvitationStatus.Pending),
            new(Guid.NewGuid(), "new3@example.test", "oid-3", Guid.Parse(Bob), At, null, InvitationStatus.Pending),
        ];

        var named = await IdentityDtoDisplayNames.WithNamesAsync(invitations, directory, CancellationToken.None);

        directory.Requests.Should().ContainSingle().Which.UserIds.Should().HaveCount(2);
        named.Select(i => i.InvitedByDisplayName).Should().Equal("Ada Lovelace", "Ada Lovelace", "Bob Builder");
    }

    [Fact]
    public void DirectoryOf_PrefersTheRegisteredDirectory_AndFallsBackToNone()
    {
        var directory = Directory();
        using var withDirectory = new ServiceCollection().AddSingleton<IIdentityDisplayNameDirectory>(directory).BuildServiceProvider();
        using var withNothing = new ServiceCollection().BuildServiceProvider();

        IdentityDtoDisplayNames.DirectoryOf(withDirectory).Should().BeSameAs(directory);
        IdentityDtoDisplayNames.DirectoryOf(withNothing).Should().BeOfType<NoIdentityDisplayNameDirectory>();
    }
}
