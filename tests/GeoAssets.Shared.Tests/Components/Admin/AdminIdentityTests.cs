using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Repositories;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Shared.Components.Admin;
using GeoAssets.Shared.Tests.Components.ServiceOrders;
using GeoAssets.Shared.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Admin;

/// <summary>
/// XD01-684 — <see cref="UserDetail"/> and <see cref="OrganizationForm"/> carry the record's own id as a copy badge in their
/// header, and <see cref="UserDetail"/> names the organizations of the user's roles elsewhere (or falls back), never
/// showing a raw GUID.
/// </summary>
public sealed class AdminIdentityTests : BunitContext
{
    private static readonly Guid UserId = new("0b1c2d3e-4f5a-4b6c-8d7e-9f0a1b2c3d4e");
    private static readonly Guid Coelba = new("c0e1ba00-0000-4000-8000-000000000684");
    private static readonly Guid Bimbo = new("b1b00000-0000-4000-8000-000000000684");
    private static readonly Guid Unnamed = new("7e1d0000-0000-4000-8000-000000000684");

    private readonly FakeScopedRoleClient _client = new();

    public AdminIdentityTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsKeyLocalizer());
        Services.AddIdBadgeServices();
    }

    private static Organization Organization(Guid id, string name) => new() { Id = id, Name = name, Slug = name, CreatedAt = default };

    // ── UserDetail ────────────────────────────────────────────────────────────

    private IRenderedComponent<UserDetail> RenderUser()
    {
        Services.AddSingleton<IUserRepository>(new UnusedUserRepository());
        Services.AddSingleton<IRoleRepository>(new FixedRoleRepository());
        Services.AddSingleton<IOrganizationRepository>(new FixedOrganizationRepository(Organization(Coelba, "COELBA"), Organization(Bimbo, "BIMBO")));
        Services.AddSingleton<IScopedRoleAdministrationClient>(_client);
        return Render<UserDetail>(p => p.Add(c => c.User, new AppUser
        {
            Id = UserId,
            Email = "tiago@bimbo.test",
            DisplayName = "Tiago",
            OrganizationId = Bimbo,
            CreatedAt = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
        }));
    }

    [Fact]
    public void UserDetail_TheHeaderCarriesTheUsersIdAsABadge_AndTheirOrganizationIsChosenByName()
    {
        var cut = RenderUser();

        cut.ShouldShowNoRawGuid();
        cut.Find("h5").ParentElement!.ShouldHaveIdBadgeFor(UserId.ToString());
        cut.FindAll("select option[selected]").Select(o => o.TextContent.Trim()).Should().Contain("BIMBO");
    }

    [Fact]
    public void UserDetail_RolesElsewhere_NameTheirOrganization_OrFallBack_EachWithABadge()
    {
        _client.UserAssignments.Add(FakeScopedRoleClient.Assignment(Coelba, "Tiago", "tiago@bimbo.test", "BIMBO", "Contractor C1", UserId));
        _client.UserAssignments.Add(FakeScopedRoleClient.Assignment(Unnamed, "Tiago", "tiago@bimbo.test", "BIMBO", "Auditor", UserId) with
        {
            OrganizationName = null,
        });

        var cut = RenderUser();

        cut.ShouldShowNoRawGuid();
        var roles = cut.FindAll(".user-scoped-role");
        roles.Should().HaveCount(2);
        roles[0].VisibleText().Should().Contain("COELBA").And.Contain("Contractor C1");
        roles[0].ShouldHaveIdBadgeFor(Coelba.ToString());
        roles[1].QuerySelector(".entity-identity-fallback")!.TextContent.Should().Be("common.unknownOrganization");
        roles[1].VisibleText().Should().Contain("Auditor");
        roles[1].ShouldHaveIdBadgeFor(Unnamed.ToString());
    }

    // ── OrganizationForm ──────────────────────────────────────────────────────

    /// <summary>Answers <see cref="GetByIdAsync"/> from the organizations it holds; every write is unused here.</summary>
    private sealed class ReadableOrganizations(params Organization[] organizations) : IOrganizationRepository
    {
        public Task<Organization?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult(organizations.FirstOrDefault(o => o.Id == id));
        public Task<IReadOnlyList<Organization>> GetAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Organization>>(organizations);
        public Task<Organization?> GetBySlugAsync(string slug, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<AppUser>> GetUsersAsync(Guid organizationId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddAsync(Organization organization, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateAsync(Organization organization, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveChangesAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    [Fact]
    public void OrganizationForm_Editing_TheHeaderCarriesTheOrganizationsIdAsABadge()
    {
        Services.AddSingleton<IOrganizationRepository>(new ReadableOrganizations(Organization(Coelba, "COELBA")));

        var cut = Render<OrganizationForm>(p => p.Add(c => c.OrganizationId, Coelba).Add(c => c.IsNew, false));

        cut.WaitForAssertion(() => cut.FindAll("h5").Should().ContainSingle());
        cut.ShouldShowNoRawGuid();
        cut.Find("h5").ParentElement!.ShouldHaveIdBadgeFor(Coelba.ToString());
    }

    [Fact]
    public void OrganizationForm_New_HasNoIdBadge()
    {
        Services.AddSingleton<IOrganizationRepository>(new ReadableOrganizations());

        var cut = Render<OrganizationForm>(p => p.Add(c => c.IsNew, true));

        cut.FindAll(".entity-id-badge").Should().BeEmpty();
    }
}
