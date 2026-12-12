using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Shared.Components.FieldWork;
using GeoAssets.Shared.Services.FieldWork;
using GeoAssets.Shared.Tests.Components.Admin;
using GeoAssets.Shared.Tests.Components.ServiceOrders;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.FieldWork;

/// <summary>XD01-650: dispatching a field-work order to a contractor's technician, and the dialog's refusals.</summary>
public sealed class FieldWorkDispatchDialogTests : BunitContext
{
    private static readonly Guid Coelba = new("c0e1ba00-0000-4000-8000-000000000650");
    private static readonly Guid Bimbo = new("b1b00000-0000-4000-8000-000000000650");

    private readonly FakeScopedRoleClient _identity = new();
    private readonly FakeFieldWorkDispatchClient _dispatch = new();
    private int _dispatched;
    private int _cancelled;

    public FieldWorkDispatchDialogTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new KeyLocalizer());
        Services.AddSingleton<IScopedRoleAdministrationClient>(_identity);
        Services.AddSingleton<IFieldWorkDispatchClient>(_dispatch);
    }

    private void GrantBimbo()
    {
        _identity.IssuedGrants.Add(new OrganizationGrantDto(
            Guid.NewGuid(), Bimbo, Coelba, "ServiceOrder", null, ["serviceorders:view"], null, null, "admin", new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), true)
        {
            OrderTypeIds = ["field-work"],
        });
        _identity.ContractedUsers.Add(new ContractedUserDto(Guid.NewGuid(), "Tiago", "tiago@bimbo.test", Bimbo, "BIMBO") { ExternalObjectId = "oid-tiago" });
    }

    private IRenderedComponent<FieldWorkDispatchDialog> RenderDialog(FieldWorkOrderSummary? order = null) =>
        Render<FieldWorkDispatchDialog>(p => p
            .Add(c => c.Visible, true)
            .Add(c => c.OrganizationId, Coelba)
            .Add(c => c.Order, order ?? FakeFieldWorkDispatchClient.Order("fw-1"))
            .Add(c => c.OnDispatched, EventCallback.Factory.Create(this, () => _dispatched++))
            .Add(c => c.OnCancel, EventCallback.Factory.Create(this, () => _cancelled++)));

    private static void Choose(IRenderedComponent<FieldWorkDispatchDialog> cut)
    {
        cut.Find("#dispatch-contractor").Change(Bimbo.ToString());
        cut.Find("#dispatch-technician").Change("oid-tiago");
    }

    [Fact]
    public void Hidden_RendersNothing()
    {
        Render<FieldWorkDispatchDialog>(p => p.Add(c => c.Visible, false).Add(c => c.Order, FakeFieldWorkDispatchClient.Order("fw-1")))
            .Markup.Trim().Should().BeEmpty();
    }

    [Fact]
    public async Task ChoosingAContractorAndItsTechnician_DispatchesTheOrderUnderItsVersion()
    {
        GrantBimbo();
        var cut = RenderDialog();

        cut.Find(".field-work-dispatch-submit").HasAttribute("disabled").Should().BeTrue("nothing is chosen yet");
        Choose(cut);
        await cut.Find(".field-work-dispatch-submit").ClickAsync(new());

        _dispatch.Dispatches.Should().ContainSingle().Which.Should().Be(("fw-1", Bimbo, "oid-tiago", _dispatch.Dispatches[0].RowVersion));
        _dispatch.Dispatches[0].RowVersion.Should().Equal(1, 2);
        _dispatched.Should().Be(1);
    }

    [Theory]
    [InlineData(FieldWorkDispatchResult.ContractorNotGranted, "fieldWorkDispatch.notGranted")]
    [InlineData(FieldWorkDispatchResult.ContractorGrantAmbiguous, "fieldWorkDispatch.ambiguous")]
    public async Task AGrantRefusal_IsExplained_WithALinkToContractorAccess(FieldWorkDispatchResult refusal, string text)
    {
        GrantBimbo();
        _dispatch.Outcome = new FieldWorkDispatchOutcome(refusal);
        var cut = RenderDialog();

        Choose(cut);
        await cut.Find(".field-work-dispatch-submit").ClickAsync(new());

        cut.Find("[data-test=dispatch-refusal]").TextContent.Should().Contain(text);
        cut.Find("[data-test=contractor-access-link]").GetAttribute("href").Should().Be(FieldWorkDispatchDialog.ContractorAccessHref);
        _dispatched.Should().Be(0);
    }

    [Fact]
    public async Task AStaleOrder_AsksForAReload_WithoutTheContractorAccessLink()
    {
        GrantBimbo();
        _dispatch.Outcome = new FieldWorkDispatchOutcome(FieldWorkDispatchResult.Stale, Message: "changed");
        var cut = RenderDialog();

        Choose(cut);
        await cut.Find(".field-work-dispatch-submit").ClickAsync(new());

        cut.Find("[data-test=dispatch-refusal]").TextContent.Should().Contain("fieldWorkDispatch.stale");
        cut.FindAll("[data-test=contractor-access-link]").Should().BeEmpty();
    }

    [Fact]
    public void NoGrantedContractor_PointsToContractorAccess()
    {
        var cut = RenderDialog();

        cut.Find("[data-test=no-contractors]").InnerHtml.Should().Contain(FieldWorkDispatchDialog.ContractorAccessHref);
    }

    [Fact]
    public void WithoutPermissionToReadTheUsers_SaysSo()
    {
        _identity.ReadFailure = new ScopedRoleAdministrationException(403, "scoped-role.forbidden", "no");

        RenderDialog().Find("[data-test=dispatch-forbidden]").TextContent.Should().Be("fieldWorkDispatch.forbidden");
    }

    [Fact]
    public void AContractorWithNoSignedInUser_OffersNoTechnician()
    {
        _identity.IssuedGrants.Add(new OrganizationGrantDto(
            Guid.NewGuid(), Bimbo, Coelba, null, null, [], null, null, "admin", new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), true));
        _identity.ContractedUsers.Add(new ContractedUserDto(Guid.NewGuid(), "Nova", "nova@bimbo.test", Bimbo, "BIMBO"));
        var cut = RenderDialog();

        cut.Find("#dispatch-contractor").Change(Bimbo.ToString());

        cut.Find("[data-test=no-technicians]").Should().NotBeNull();
        cut.Find(".field-work-dispatch-submit").HasAttribute("disabled").Should().BeTrue();
    }

    [Fact]
    public void Cancel_ClosesTheDialog()
    {
        GrantBimbo();
        var cut = RenderDialog();

        cut.Find(".btn-secondary").Click();

        _cancelled.Should().Be(1);
    }
}
