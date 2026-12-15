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
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Admin;

/// <summary>
/// XD01-684 — <see cref="IssuedGrantDialog"/> picks a grant's order types by name from the host's
/// <see cref="OrderTypeRegistry"/> (typing their ids only without one), and a new grant's scope among the scopes the
/// organization's grants already use (by name), or another one typed with its name; the scope's name is sent.
/// </summary>
public sealed class IssuedGrantDialogPickersTests : BunitContext
{
    private const string GuidScope = "a7b8c9d0-e1f2-4a3b-8c4d-5e6f7a8b9c0d";

    private static readonly Guid Coelba = new("c0e1ba00-0000-4000-8000-000000000684");
    private static readonly Guid Bimbo = new("b1b00000-0000-4000-8000-000000000684");

    private readonly FakeScopedRoleClient _client = new();
    private int _saved;

    public IssuedGrantDialogPickersTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsKeyLocalizer());
        Services.AddSingleton<IScopedRoleAdministrationClient>(_client);
        Services.AddSingleton<IOrganizationRepository>(new FixedOrganizationRepository(
            new Organization { Id = Coelba, Name = "COELBA", CreatedAt = default },
            new Organization { Id = Bimbo, Name = "BIMBO", CreatedAt = default }));
        Services.AddSingleton<IPermissionRepository>(new FixedPermissionRepository(
            new AppPermission { Code = "serviceorders:read", Resource = "serviceorders", Action = "read", Description = "permissions.serviceorders.read" }));
        Services.AddSingleton<IRoleRepository>(new FixedRoleRepository());
        Services.AddIdBadgeServices();
    }

    private void WithOrderTypes(params (string Id, string Name)[] types)
    {
        var registry = new OrderTypeRegistry();
        foreach (var (id, name) in types)
            registry.Register(new OrderType { Id = id, DisplayName = name });
        Services.AddSingleton(registry);
    }

    private static OrganizationGrantDto IssuedGrant(string? scopeId, string? scopeName = null, params string[] orderTypes) =>
        new(Guid.NewGuid(), Bimbo, Coelba, "ServiceOrder", scopeId, ["serviceorders:read"], null, null, "admin@coelba.test",
            new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), true)
        {
            ScopeName = scopeName,
            OrderTypeIds = orderTypes,
            Source = OrganizationGrantSources.Administrator,
        };

    private IRenderedComponent<IssuedGrantDialog> RenderDialog(OrganizationGrantDto? grant = null, IReadOnlyList<OrganizationGrantDto>? issued = null) =>
        Render<IssuedGrantDialog>(p =>
        {
            p.Add(c => c.Visible, true)
                .Add(c => c.OrganizationId, Coelba)
                .Add(c => c.Grant, grant)
                .Add(c => c.OnSaved, EventCallback.Factory.Create(this, () => _saved++));
            if (issued is not null) p.Add(c => c.IssuedGrants, issued);
        });

    private static void ChooseBimboReadingServiceOrders(IRenderedComponent<IssuedGrantDialog> cut)
    {
        cut.Find("#issued-grant-grantee").Change(Bimbo.ToString());
        cut.Find("#issued-grant-action-serviceorders-read").Change(true);
        cut.Find("#issued-grant-resource-type").Change("ServiceOrder");
    }

    private IssuedGrantCreateRequest Issue(IRenderedComponent<IssuedGrantDialog> cut)
    {
        cut.Find("button.issued-grant-submit").Click();
        cut.WaitForAssertion(() => _saved.Should().Be(1));
        return _client.Issued.Single().Request;
    }

    // ── Order types ───────────────────────────────────────────────────────────

    [Fact]
    public void OrderTypes_AreCheckedByName_FromTheRegistry_AndTheCheckedIdsAreSent()
    {
        WithOrderTypes(("cut", "Disconnection"), ("reconnect", "Reconnection"));
        var cut = RenderDialog();
        ChooseBimboReadingServiceOrders(cut);

        cut.FindAll("#issued-grant-order-types").Should().BeEmpty("the registry's types are checked, not typed");
        var boxes = cut.FindAll(".issued-grant-order-types input[type=checkbox]");
        boxes.Select(b => b.GetAttribute("value")).Should().Equal("cut", "reconnect");
        cut.Find(".issued-grant-order-types").VisibleText().Should().Contain("Disconnection").And.Contain("Reconnection");

        boxes.Single(b => string.Equals(b.GetAttribute("value"), "reconnect", StringComparison.Ordinal)).Change(true);

        Issue(cut).Rules.OrderTypeIds.Should().Equal("reconnect");
    }

    [Fact]
    public void Editing_PreselectsTheGrantsOrderTypes_KeepingAnUnknownOneWithABadge()
    {
        WithOrderTypes(("cut", "Disconnection"), ("reconnect", "Reconnection"));
        var grant = IssuedGrant("2927408", "Salvador", "cut", "legacy-type");
        _client.IssuedGrants.Add(grant);
        var cut = RenderDialog(grant);

        var boxes = cut.FindAll(".issued-grant-order-types input[type=checkbox]");
        boxes.Where(b => b.HasAttribute("checked")).Select(b => b.GetAttribute("value")).Should().BeEquivalentTo("cut", "legacy-type");
        var legacy = boxes.Single(b => string.Equals(b.GetAttribute("value"), "legacy-type", StringComparison.Ordinal)).ParentElement!;
        legacy.VisibleText().Should().Contain("admin.contractorAccess.grantForm.unknownOrderType");
        legacy.ShouldHaveIdBadgeFor("legacy-type");

        cut.Find("button.issued-grant-submit").Click();

        cut.WaitForAssertion(() => _client.Updated.Should().ContainSingle());
        _client.Updated.Single().Rules.OrderTypeIds.Should().BeEquivalentTo("cut", "legacy-type");
    }

    [Fact]
    public void AnEmptyRegistry_LeavesTheOrderTypesTyped()
    {
        WithOrderTypes();
        var cut = RenderDialog();
        ChooseBimboReadingServiceOrders(cut);

        cut.FindAll(".issued-grant-order-types input[type=checkbox]").Should().BeEmpty();
        cut.Find("#issued-grant-order-types").Change("cut, reconnect");

        Issue(cut).Rules.OrderTypeIds.Should().Equal("cut", "reconnect");
    }

    // ── Scope ─────────────────────────────────────────────────────────────────

    private static OrganizationGrantDto[] GrantsWithScopes() =>
    [
        IssuedGrant("2927408", "Salvador"),
        IssuedGrant("2927408"),
        IssuedGrant(GuidScope),
        IssuedGrant(scopeId: null),
    ];

    [Fact]
    public void TheScope_IsPickedAmongTheOrganizationsScopes_ByName_WithNoScopeAndOther_AndNoRawGuid()
    {
        var cut = RenderDialog(issued: GrantsWithScopes());

        cut.FindAll("input#issued-grant-scope").Should().BeEmpty("the id is typed only for another scope");
        var options = cut.FindAll("#issued-grant-scope-choice option").ToList();
        options.Should().HaveCount(4, "no scope, the two distinct scopes, and another one");
        options[0].GetAttribute("value").Should().BeEmpty();
        options[0].TextContent.Trim().Should().Be("admin.contractorAccess.grantForm.noScope");
        options[^1].TextContent.Trim().Should().Be("admin.contractorAccess.grantForm.otherScope");
        options.Single(o => string.Equals(o.GetAttribute("value"), "2927408", StringComparison.Ordinal)).TextContent.Trim().Should().Be("Salvador");
        options.Single(o => string.Equals(o.GetAttribute("value"), GuidScope, StringComparison.Ordinal)).TextContent
            .Should().Contain("admin.contractorAccess.unnamedScope");
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void PickingAKnownScope_SendsItsIdAndName()
    {
        var cut = RenderDialog(issued: GrantsWithScopes());
        ChooseBimboReadingServiceOrders(cut);

        cut.Find("#issued-grant-scope-choice").Change("2927408");

        var request = Issue(cut);
        request.ScopeId.Should().Be("2927408");
        request.ScopeName.Should().Be("Salvador");
    }

    [Fact]
    public void NoScope_SendsNone()
    {
        var cut = RenderDialog(issued: GrantsWithScopes());
        ChooseBimboReadingServiceOrders(cut);

        var request = Issue(cut);
        request.ScopeId.Should().BeNull();
        request.ScopeName.Should().BeNull();
    }

    [Fact]
    public void Other_RevealsTheScopeIdAndNameInputs_WhoseValuesAreSent()
    {
        var cut = RenderDialog(issued: GrantsWithScopes());
        ChooseBimboReadingServiceOrders(cut);

        cut.Find("#issued-grant-scope-choice").Change(cut.FindAll("#issued-grant-scope-choice option")[^1].GetAttribute("value"));
        cut.Find("#issued-grant-scope").Change(" 2910800 ");
        cut.Find("#issued-grant-scope-name").Change(" Feira de Santana ");

        var request = Issue(cut);
        request.ScopeId.Should().Be("2910800");
        request.ScopeName.Should().Be("Feira de Santana");
    }

    [Fact]
    public void WithoutKnownScopes_TheScopeIsTyped_WithItsName()
    {
        var cut = RenderDialog();
        ChooseBimboReadingServiceOrders(cut);

        cut.FindAll("#issued-grant-scope-choice").Should().BeEmpty();
        cut.Find("#issued-grant-scope").Change("2927408");
        cut.Find("#issued-grant-scope-name").Change("Salvador");

        var request = Issue(cut);
        request.ScopeId.Should().Be("2927408");
        request.ScopeName.Should().Be("Salvador");
    }
}
