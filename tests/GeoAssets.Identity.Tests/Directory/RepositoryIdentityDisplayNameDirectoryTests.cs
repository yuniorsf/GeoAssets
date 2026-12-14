using FluentAssertions;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Directory;
using Xunit;

namespace GeoAssets.Identity.Tests.Directory;

/// <summary>
/// XD01-682: <see cref="RepositoryIdentityDisplayNameDirectory"/> resolves a whole response's user and organization ids in one
/// batch read per repository — never one read per id — and no read at all when there is nothing to resolve.
/// </summary>
public sealed class RepositoryIdentityDisplayNameDirectoryTests
{
    private static readonly DateTime CreatedAt = new(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc);

    private static readonly AppUser Ada = User("a0a0a0a0-0000-4000-8000-000000000682", "Ada Lovelace", "ada@example.com");
    private static readonly AppUser Bob = User("b0b0b0b0-0000-4000-8000-000000000682", "   ", "bob@example.com");
    private static readonly AppUser Nameless = User("f0f0f0f0-0000-4000-8000-000000000682", "", " ");
    private static readonly Organization Coelba = Org("c0c0c0c0-0000-4000-8000-000000000682", "COELBA");
    private static readonly Organization Isp = Org("d0d0d0d0-0000-4000-8000-000000000682", "Fibra Rápida");
    private static readonly Guid Unknown = new("e0e0e0e0-0000-4000-8000-000000000682");

    private static AppUser User(string id, string displayName, string email) =>
        new() { Id = new Guid(id), DisplayName = displayName, Email = email, CreatedAt = CreatedAt };

    private static Organization Org(string id, string name) => new() { Id = new Guid(id), Name = name, Slug = name, CreatedAt = CreatedAt };

    private static IdentityDisplayNameRequest Request(IReadOnlyCollection<string>? users = null, IReadOnlyCollection<Guid>? organizations = null) =>
        new(users ?? [], organizations ?? []);

    private readonly BatchingUserRepository _users = new(Ada, Bob, Nameless);
    private readonly BatchingOrganizationRepository _organizations = new(Coelba, Isp);

    private RepositoryIdentityDisplayNameDirectory Sut() => new(_users, _organizations);

    [Fact]
    public async Task ResolvesUsersByDisplayName_AndOrganizationsByName()
    {
        var names = await Sut().ResolveAsync(Request([Ada.Id.ToString()], [Coelba.Id, Isp.Id]));

        names.UserName(Ada.Id.ToString()).Should().Be("Ada Lovelace");
        names.OrganizationName(Coelba.Id).Should().Be("COELBA");
        names.OrganizationName(Isp.Id).Should().Be("Fibra Rápida");
    }

    [Fact]
    public async Task AUserWithoutADisplayName_IsNamedByEmail_AndOneWithNeither_IsLeftOut()
    {
        var names = await Sut().ResolveAsync(Request([Bob.Id.ToString(), Nameless.Id.ToString()]));

        names.UserName(Bob.Id.ToString()).Should().Be("bob@example.com");
        names.UserName(Nameless.Id.ToString()).Should().BeNull();
        names.Users.Should().NotContainKey(Nameless.Id.ToString());
    }

    [Fact]
    public async Task UnknownIds_AreSimplyAbsent()
    {
        var names = await Sut().ResolveAsync(Request([Unknown.ToString()], [Unknown]));

        names.UserName(Unknown.ToString()).Should().BeNull();
        names.OrganizationName(Unknown).Should().BeNull();
        names.Users.Should().BeEmpty();
        names.Organizations.Should().BeEmpty();
    }

    [Fact]
    public async Task ManyIds_WithDuplicates_AreReadInExactlyOneBatchPerRepository_AndNeverOneByOne()
    {
        var userIds = new[] { Ada.Id.ToString(), Bob.Id.ToString(), Ada.Id.ToString(), Unknown.ToString(), Ada.Id.ToString().ToUpperInvariant() };
        var organizationIds = new[] { Coelba.Id, Isp.Id, Coelba.Id, Unknown };

        var names = await Sut().ResolveAsync(Request(userIds, organizationIds));

        _users.BatchReads.Should().ContainSingle()
            .Which.Distinct().Should().BeEquivalentTo([Ada.Id, Bob.Id, Unknown]);
        _organizations.BatchReads.Should().ContainSingle()
            .Which.Should().BeEquivalentTo([Coelba.Id, Isp.Id, Unknown]).And.OnlyHaveUniqueItems();
        _users.ByIdReads.Should().BeEmpty();
        _organizations.ByIdReads.Should().BeEmpty();
        names.UserName(Ada.Id.ToString()).Should().Be("Ada Lovelace");
        names.OrganizationName(Isp.Id).Should().Be("Fibra Rápida");
    }

    [Fact]
    public async Task NonGuidUserIds_AreSkipped_WithoutAnyUserRead()
    {
        var names = await Sut().ResolveAsync(Request(["bss-webhook", "dispatch-agent", "  "], [Coelba.Id]));

        _users.BatchReads.Should().BeEmpty();
        _users.ByIdReads.Should().BeEmpty();
        names.UserName("bss-webhook").Should().BeNull();
        names.OrganizationName(Coelba.Id).Should().Be("COELBA");
    }

    [Fact]
    public async Task NonGuidUserIds_AreLeftOutOfTheBatch_NextToGuidOnes()
    {
        var names = await Sut().ResolveAsync(Request(["bss-webhook", Ada.Id.ToString()]));

        _users.BatchReads.Should().ContainSingle().Which.Should().Equal(Ada.Id);
        names.UserName(Ada.Id.ToString()).Should().Be("Ada Lovelace");
        names.UserName("bss-webhook").Should().BeNull();
    }

    [Fact]
    public async Task NothingToResolve_ReadsNoRepository()
    {
        var names = await Sut().ResolveAsync(Request());

        _users.BatchReads.Should().BeEmpty();
        _organizations.BatchReads.Should().BeEmpty();
        names.Users.Should().BeEmpty();
        names.Organizations.Should().BeEmpty();
    }

    [Fact]
    public async Task OnlyTheEmptyOrganizationId_ReadsNoOrganization()
    {
        var names = await Sut().ResolveAsync(Request(organizations: [Guid.Empty, Guid.Empty]));

        _organizations.BatchReads.Should().BeEmpty();
        _users.BatchReads.Should().BeEmpty();
        names.OrganizationName(Guid.Empty).Should().BeNull();
    }

    [Fact]
    public async Task OnlyOrganizations_ReadsNoUser_AndOnlyUsers_ReadsNoOrganization()
    {
        await Sut().ResolveAsync(Request(organizations: [Coelba.Id]));
        await Sut().ResolveAsync(Request(users: [Ada.Id.ToString()]));

        _organizations.BatchReads.Should().ContainSingle();
        _users.BatchReads.Should().ContainSingle();
    }

    [Fact]
    public async Task UserIds_AreLookedUpIgnoringCase()
    {
        var sent = Ada.Id.ToString().ToUpperInvariant();

        var names = await Sut().ResolveAsync(Request([sent]));

        names.UserName(sent).Should().Be("Ada Lovelace");
        names.UserName(Ada.Id.ToString()).Should().Be("Ada Lovelace", "a Guid is written in lower case");
    }

    [Fact]
    public async Task TheCallersCancellation_IsHandedToTheRepositories()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var act = () => Sut().ResolveAsync(Request([Ada.Id.ToString()], [Coelba.Id]), cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // ── Ids that are emails (XD01-682: AssignedBy/GrantedBy record the caller's email) ─────────────

    [Fact]
    public async Task AnEmailId_IsResolvedByEmail_AndKeyedAsSent()
    {
        var names = await Sut().ResolveAsync(Request(["ADA@example.com"]));

        names.UserName("ADA@example.com").Should().Be("Ada Lovelace");
        names.UserName("ada@example.com").Should().Be("Ada Lovelace", "user ids are looked up ignoring case");
        _users.EmailBatchReads.Should().ContainSingle();
    }

    [Fact]
    public async Task AnEmailOfAUserWithoutADisplayName_IsNamedByTheEmail()
    {
        var names = await Sut().ResolveAsync(Request(["bob@example.com"]));

        names.UserName("bob@example.com").Should().Be("bob@example.com");
    }

    [Fact]
    public async Task OnlyEmails_ReadNoUserById()
    {
        var names = await Sut().ResolveAsync(Request(["ada@example.com", "nobody@example.com"]));

        _users.BatchReads.Should().BeEmpty();
        _users.EmailBatchReads.Should().ContainSingle();
        _users.ByIdReads.Should().BeEmpty();
        _users.ByEmailReads.Should().BeEmpty("emails are read in one batch, never one by one");
        names.UserName("nobody@example.com").Should().BeNull();
    }

    [Fact]
    public async Task GuidsEmailsAndLiterals_AreReadInOneBatchOfEachKind_AndLiteralsSkipped()
    {
        var ids = new[] { Ada.Id.ToString(), "bob@example.com", "bss-webhook", Unknown.ToString(), "ada@example.com", "BOB@example.com" };

        var names = await Sut().ResolveAsync(Request(ids, [Coelba.Id]));

        _users.BatchReads.Should().ContainSingle().Which.Distinct().Should().BeEquivalentTo([Ada.Id, Unknown]);
        var emails = _users.EmailBatchReads.Should().ContainSingle().Subject;
        emails.Should().NotContain("bss-webhook");
        emails.Select(e => e.ToUpperInvariant()).Distinct(StringComparer.Ordinal).Should().BeEquivalentTo(["BOB@EXAMPLE.COM", "ADA@EXAMPLE.COM"]);
        _users.ByIdReads.Should().BeEmpty();
        _users.ByEmailReads.Should().BeEmpty();
        _organizations.BatchReads.Should().ContainSingle();
        names.UserName(Ada.Id.ToString()).Should().Be("Ada Lovelace");
        names.UserName("bob@example.com").Should().Be("bob@example.com");
        names.UserName("BOB@example.com").Should().Be("bob@example.com");
        names.UserName("ada@example.com").Should().Be("Ada Lovelace");
        names.UserName("bss-webhook").Should().BeNull();
    }

    [Fact]
    public async Task ALiteralWithoutAnAt_IsNeitherAGuidNorAnEmail_AndReadsNothing()
    {
        await Sut().ResolveAsync(Request(["bss-webhook", "dispatch-agent"]));

        _users.BatchReads.Should().BeEmpty();
        _users.EmailBatchReads.Should().BeEmpty();
    }
}
