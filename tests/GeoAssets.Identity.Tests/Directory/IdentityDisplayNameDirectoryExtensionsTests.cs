using FluentAssertions;
using GeoAssets.Identity.Directory;
using Xunit;

namespace GeoAssets.Identity.Tests.Directory;

/// <summary>
/// XD01-682: <see cref="IdentityDisplayNameDirectoryExtensions.ResolveDistinctAsync"/> — the one lookup of a response's ids:
/// blanks and the empty organization dropped, duplicates sent once, nothing sent when nothing is left, and more than
/// <see cref="IdentityDisplayNameRequest.MaxIds"/> ids split into requests the kernel accepts.
/// </summary>
public sealed class IdentityDisplayNameDirectoryExtensionsTests
{
    private const string Ada = "a0a0a0a0-0000-4000-8000-000000000682";
    private static readonly Guid Coelba = new("c0c0c0c0-0000-4000-8000-000000000682");

    private sealed class Recording : IIdentityDisplayNameDirectory
    {
        public List<IdentityDisplayNameRequest> Requests { get; } = [];

        public Task<IdentityDisplayNames> ResolveAsync(IdentityDisplayNameRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(new IdentityDisplayNames(
                request.UserIds.ToDictionary(id => id, id => "name of " + id, StringComparer.OrdinalIgnoreCase),
                request.OrganizationIds.ToDictionary(id => id, id => "org " + id)));
        }
    }

    [Fact]
    public async Task SendsEachIdOnce_AndDropsBlanksAndTheEmptyOrganization()
    {
        var directory = new Recording();

        var names = await directory.ResolveDistinctAsync(
            [Ada, null, " ", Ada.ToUpperInvariant(), Ada],
            [Coelba, null, Guid.Empty, Coelba]);

        var request = directory.Requests.Should().ContainSingle().Subject;
        request.UserIds.Should().ContainSingle();
        request.OrganizationIds.Should().Equal(Coelba);
        names.UserName(Ada).Should().Be("name of " + Ada);
    }

    [Fact]
    public async Task NothingLeft_CallsNoDirectory()
    {
        var directory = new Recording();

        var names = await directory.ResolveDistinctAsync([null, "", "  "], [null, Guid.Empty]);

        directory.Requests.Should().BeEmpty();
        names.Users.Should().BeEmpty();
        names.Organizations.Should().BeEmpty();
    }

    [Fact]
    public async Task MoreThanMaxIds_AreSplitIntoAcceptedRequests_AndTheirNamesMerged()
    {
        var directory = new Recording();
        var users = Enumerable.Range(0, (2 * IdentityDisplayNameRequest.MaxIds) + 1).Select(_ => Guid.NewGuid().ToString()).ToList();
        var organizations = Enumerable.Range(0, IdentityDisplayNameRequest.MaxIds + 1).Select(_ => (Guid?)Guid.NewGuid()).ToList();

        var names = await directory.ResolveDistinctAsync(users, organizations);

        directory.Requests.Should().HaveCount(3);
        directory.Requests.Should().OnlyContain(r => r.UserIds.Count <= IdentityDisplayNameRequest.MaxIds
            && r.OrganizationIds.Count <= IdentityDisplayNameRequest.MaxIds);
        names.Users.Should().HaveCount(users.Count);
        names.Organizations.Should().HaveCount(organizations.Count);
        names.UserName(users[^1]).Should().Be("name of " + users[^1]);
    }
}
