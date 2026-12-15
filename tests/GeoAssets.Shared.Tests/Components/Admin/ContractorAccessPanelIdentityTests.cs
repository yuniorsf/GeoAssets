using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Repositories;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Shared.Components.Admin;
using GeoAssets.Shared.Tests.Components.ServiceOrders;
using GeoAssets.Shared.Tests.TestSupport;
using GeoAssets.Workflow.Orders;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Admin;

/// <summary>
/// XD01-684 — the "Contractor access" panel names every organization, scope, order type and person it lists (the server's
/// resolved names first), falls back to a localized text where a name is missing, carries each GUID only as a copy badge,
/// and hands its grants' scopes to the issue dialog.
/// </summary>
public sealed class ContractorAccessPanelIdentityTests : BunitContext
{
    private const string GuidScope = "a7b8c9d0-e1f2-4a3b-8c4d-5e6f7a8b9c0d";
    private const string AdminUserId = "b8c9d0e1-f2a3-4b4c-9d5e-6f7a8b9c0d1e";

    private static readonly Guid Coelba = new("c0e1ba00-0000-4000-8000-000000000684");
    private static readonly Guid Bimbo = new("b1b00000-0000-4000-8000-000000000684");
    private static readonly Guid Stranger = new("5a5a5a5a-0000-4000-8000-000000000684");

    private readonly FakeScopedRoleClient _client = new();

    public ContractorAccessPanelIdentityTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsKeyLocalizer());
        Services.AddSingleton<IOrganizationRepository>(new FixedOrganizationRepository(
            new Organization { Id = Coelba, Name = "COELBA", CreatedAt = default },
            new Organization { Id = Bimbo, Name = "BIMBO", CreatedAt = default }));
        Services.AddSingleton<IRoleRepository>(new FixedRoleRepository(new AppRole { Name = "Contractor C1" }));
        Services.AddSingleton<IPermissionRepository>(new FixedPermissionRepository(
            new AppPermission { Code = "serviceorders:read", Resource = "serviceorders", Action = "read", Description = "permissions.serviceorders.read" }));
        Services.AddSingleton<IScopedRoleAdministrationClient>(_client);
        Services.AddIdBadgeServices();

        var registry = new OrderTypeRegistry();
        registry.Register(new OrderType { Id = "cut", DisplayName = "Disconnection" });
        Services.AddSingleton(registry);
    }

    private static OrganizationGrantDto Grant(Guid grantee, string? scopeId = null, string grantedBy = AdminUserId) =>
        new(Guid.NewGuid(), grantee, Coelba, "ServiceOrder", scopeId, ["serviceorders:read"], null, null, grantedBy,
            new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), true)
        {
            Source = OrganizationGrantSources.Administrator,
        };

    private IRenderedComponent<ContractorAccessPanel> RenderPanel() =>
        Render<ContractorAccessPanel>(p => p.Add(c => c.OrganizationId, Coelba));

    private static IElement Row(IRenderedComponent<ContractorAccessPanel> cut, int index) =>
        cut.FindAll("table.contractor-grants tbody tr")[index];

    [Fact]
    public void Grants_NameTheGrantee_TheServersNameFirst_ThenTheRepositorys_ElseTheFallback_EachWithABadge()
    {
        _client.IssuedGrants.Add(Grant(Bimbo) with { GranteeOrganizationName = "BIMBO Telecom" });
        _client.IssuedGrants.Add(Grant(Bimbo));
        _client.IssuedGrants.Add(Grant(Stranger));

        var cut = RenderPanel();

        cut.ShouldShowNoRawGuid();
        Row(cut, 0).QuerySelector(".contractor-grant-grantee .entity-identity-label")!.TextContent.Should().Be("BIMBO Telecom");
        Row(cut, 1).QuerySelector(".contractor-grant-grantee .entity-identity-label")!.TextContent.Should().Be("BIMBO");
        Row(cut, 2).QuerySelector(".contractor-grant-grantee .entity-identity-fallback")!.TextContent.Should().Be("common.unknownOrganization");
        Row(cut, 0).QuerySelector(".contractor-grant-grantee")!.ShouldHaveIdBadgeFor(Bimbo.ToString());
        Row(cut, 2).QuerySelector(".contractor-grant-grantee")!.ShouldHaveIdBadgeFor(Stranger.ToString());
    }

    [Fact]
    public void Grants_NameTheirScope_OrShowANonGuidScopeAsItIs_OrFallBack()
    {
        _client.IssuedGrants.Add(Grant(Bimbo, "2927408") with { ScopeName = "Salvador" });
        _client.IssuedGrants.Add(Grant(Bimbo, "2927408"));
        _client.IssuedGrants.Add(Grant(Bimbo, GuidScope));
        _client.IssuedGrants.Add(Grant(Bimbo));

        var cut = RenderPanel();

        cut.ShouldShowNoRawGuid();
        var named = Row(cut, 0).QuerySelector(".contractor-grant-scope")!;
        named.QuerySelector(".entity-identity-label")!.TextContent.Should().Be("Salvador");
        named.ShouldHaveIdBadgeFor("2927408");
        Row(cut, 1).QuerySelector(".contractor-grant-scope .entity-identity-label")!.TextContent.Should().Be("2927408");
        var unnamed = Row(cut, 2).QuerySelector(".contractor-grant-scope")!;
        unnamed.QuerySelector(".entity-identity-fallback").Should().NotBeNull();
        unnamed.ShouldHaveIdBadgeFor(GuidScope);
        Row(cut, 3).QuerySelector(".contractor-grant-scope")!.TextContent.Trim().Should().Be("admin.contractorAccess.all");
    }

    [Fact]
    public void Grants_NameTheirOrderTypesFromTheRegistry_AnUnknownOneByItsId()
    {
        _client.IssuedGrants.Add(Grant(Bimbo) with { OrderTypeIds = ["cut", "legacy-type"] });

        var cut = RenderPanel();

        Row(cut, 0).QuerySelector(".contractor-grant-order-types")!.TextContent.Should().Be("Disconnection, legacy-type");
    }

    [Fact]
    public void Grants_NameWhoGrantedThem_AServiceByItsName_AnUnnamedUserByTheFallback()
    {
        _client.IssuedGrants.Add(Grant(Bimbo) with { GrantedByDisplayName = "Ana Admin" });
        _client.IssuedGrants.Add(Grant(Bimbo));
        _client.IssuedGrants.Add(Grant(Bimbo, grantedBy: "ip-billing-sync"));

        var cut = RenderPanel();

        cut.ShouldShowNoRawGuid();
        var byName = Row(cut, 0).QuerySelector(".contractor-grant-granted-by")!;
        byName.QuerySelector(".entity-identity-label")!.TextContent.Should().Be("Ana Admin");
        byName.ShouldHaveIdBadgeFor(AdminUserId);
        var unnamed = Row(cut, 1).QuerySelector(".contractor-grant-granted-by")!;
        unnamed.QuerySelector(".entity-identity-fallback")!.TextContent.Should().Be("common.unknownUser");
        unnamed.ShouldHaveIdBadgeFor(AdminUserId);
        Row(cut, 2).QuerySelector(".contractor-grant-granted-by .entity-identity-label")!.TextContent.Should().Be("ip-billing-sync");
    }

    [Fact]
    public void Assignments_NameTheUser_TheirOrganization_AndWhoAssignedIt_EachIdOnlyAsABadge()
    {
        var named = FakeScopedRoleClient.Assignment(Coelba, "Tiago", "tiago@bimbo.test", "BIMBO", "Contractor C1") with
        {
            UserOrganizationId = Bimbo,
            AssignedBy = AdminUserId,
            AssignedByDisplayName = "Ana Admin",
        };
        var unnamed = FakeScopedRoleClient.Assignment(Coelba, "Rui", "rui@stranger.test", "STRANGER", "Contractor C1") with
        {
            UserOrganizationId = Stranger,
            UserOrganizationName = null,
            AssignedBy = AdminUserId,
        };
        _client.Assignments.Add(named);
        _client.Assignments.Add(unnamed);

        var cut = RenderPanel();

        cut.ShouldShowNoRawGuid();
        var rows = cut.FindAll("table.contractor-assignments tbody tr");
        rows[0].VisibleText().Should().Contain("Tiago").And.Contain("tiago@bimbo.test").And.Contain("BIMBO").And.Contain("Ana Admin");
        rows[0].ShouldHaveIdBadgeFor(named.UserId.ToString());
        rows[0].ShouldHaveIdBadgeFor(Bimbo.ToString());
        rows[0].QuerySelector(".contractor-assignment-assigned-by")!.ShouldHaveIdBadgeFor(AdminUserId);
        rows[1].VisibleText().Should().Contain("common.unknownOrganization");
        rows[1].ShouldHaveIdBadgeFor(Stranger.ToString());
        rows[1].QuerySelector(".contractor-assignment-assigned-by .entity-identity-fallback")!.TextContent.Should().Be("common.unknownUser");
    }

    [Fact]
    public void TheIssueDialog_OffersTheScopesOfTheOrganizationsGrants()
    {
        _client.IssuedGrants.Add(Grant(Bimbo, "2927408") with { ScopeName = "Salvador" });
        var cut = RenderPanel();

        cut.Find("button.contractor-issue-grant").Click();

        cut.FindAll("#issued-grant-scope-choice option").Select(o => o.TextContent.Trim()).Should().Contain("Salvador");
        cut.ShouldShowNoRawGuid();
    }
}
