using FluentAssertions;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Repositories;
using Xunit;

namespace GeoAssets.Identity.Tests.Directory;

/// <summary>
/// XD01-682: the default <see cref="IUserRepository.GetByIdsAsync"/> and <see cref="IOrganizationRepository.GetByIdsAsync"/>
/// — one <c>GetByIdAsync</c> per distinct id, unknown ids absent, an empty input answered without a read.
/// </summary>
public sealed class RepositoryBatchReadDefaultsTests
{
    private static readonly DateTime CreatedAt = new(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc);

    private static readonly AppUser Ada = new() { Id = new("a0a0a0a0-0000-4000-8000-000000000682"), DisplayName = "Ada", CreatedAt = CreatedAt };
    private static readonly AppUser Bob = new() { Id = new("b0b0b0b0-0000-4000-8000-000000000682"), DisplayName = "Bob", CreatedAt = CreatedAt };
    private static readonly Organization Coelba = new() { Id = new("c0c0c0c0-0000-4000-8000-000000000682"), Name = "COELBA", CreatedAt = CreatedAt };
    private static readonly Organization Isp = new() { Id = new("d0d0d0d0-0000-4000-8000-000000000682"), Name = "ISP", CreatedAt = CreatedAt };
    private static readonly Guid Unknown = new("e0e0e0e0-0000-4000-8000-000000000682");

    [Fact]
    public async Task Users_ReadsEachDistinctIdOnce_AndLeavesUnknownIdsOut()
    {
        var store = new InMemoryUserRepository(Ada, Bob);
        IUserRepository repository = store;

        var users = await repository.GetByIdsAsync([Ada.Id, Bob.Id, Ada.Id, Unknown]);

        users.Should().BeEquivalentTo([Ada, Bob]);
        store.ByIdReads.Should().BeEquivalentTo([Ada.Id, Bob.Id, Unknown]);
        store.ByIdReads.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Users_EmptyIds_ReadsNothing()
    {
        var store = new InMemoryUserRepository(Ada);
        IUserRepository repository = store;

        var users = await repository.GetByIdsAsync([]);

        users.Should().BeEmpty();
        store.ByIdReads.Should().BeEmpty();
    }

    [Fact]
    public Task Users_NullIds_Throws()
    {
        IUserRepository repository = new InMemoryUserRepository();

        var act = () => repository.GetByIdsAsync(null!);

        return act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task Organizations_ReadsEachDistinctIdOnce_AndLeavesUnknownIdsOut()
    {
        var store = new InMemoryOrganizationRepository(Coelba, Isp);
        IOrganizationRepository repository = store;

        var organizations = await repository.GetByIdsAsync([Isp.Id, Unknown, Isp.Id, Coelba.Id]);

        organizations.Should().BeEquivalentTo([Coelba, Isp]);
        store.ByIdReads.Should().BeEquivalentTo([Isp.Id, Unknown, Coelba.Id]);
        store.ByIdReads.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Organizations_EmptyIds_ReadsNothing()
    {
        var store = new InMemoryOrganizationRepository(Coelba);
        IOrganizationRepository repository = store;

        var organizations = await repository.GetByIdsAsync([]);

        organizations.Should().BeEmpty();
        store.ByIdReads.Should().BeEmpty();
    }

    [Fact]
    public Task Organizations_NullIds_Throws()
    {
        IOrganizationRepository repository = new InMemoryOrganizationRepository();

        var act = () => repository.GetByIdsAsync(null!);

        return act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task UsersByEmail_ReadsEachDistinctEmailOnce_IgnoringCaseAndBlanks_AndLeavesUnknownOnesOut()
    {
        var ada = new AppUser { Id = Ada.Id, DisplayName = "Ada", Email = "ada@example.com", CreatedAt = CreatedAt };
        var bob = new AppUser { Id = Bob.Id, DisplayName = "Bob", Email = "bob@example.com", CreatedAt = CreatedAt };
        var store = new InMemoryUserRepository(ada, bob);
        IUserRepository repository = store;

        var users = await repository.GetByEmailsAsync(["ada@example.com", "ADA@example.com", "bob@example.com", " ", "", "nobody@example.com"]);

        users.Should().BeEquivalentTo([ada, bob]);
        store.ByEmailReads.Should().HaveCount(3);
        store.ByEmailReads.Select(e => e.ToUpperInvariant()).Should().BeEquivalentTo(["ADA@EXAMPLE.COM", "BOB@EXAMPLE.COM", "NOBODY@EXAMPLE.COM"]);
    }

    [Fact]
    public async Task UsersByEmail_EmptyOrBlankEmails_ReadNothing()
    {
        var store = new InMemoryUserRepository(Ada);
        IUserRepository repository = store;

        (await repository.GetByEmailsAsync([])).Should().BeEmpty();
        (await repository.GetByEmailsAsync(["", "   "])).Should().BeEmpty();

        store.ByEmailReads.Should().BeEmpty();
    }
}
