using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Shared.Pages;
using GeoAssets.Shared.Services.FieldWork;
using GeoAssets.Shared.Tests.Components.Admin;
using GeoAssets.Shared.Tests.Components.ServiceOrders;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.FieldWork;

/// <summary>XD01-650: the dispatcher's field-work order list — paged, by state — and its dispatch.</summary>
public sealed class FieldWorkDispatchPageTests : BunitContext
{
    private readonly FakeFieldWorkDispatchClient _dispatch = new();

    public FieldWorkDispatchPageTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new KeyLocalizer());
        Services.AddSingleton<IScopedRoleAdministrationClient>(new FakeScopedRoleClient());
    }

    private IRenderedComponent<FieldWorkDispatch> RenderPage()
    {
        Services.AddSingleton<IFieldWorkDispatchClient>(_dispatch);
        return Render<FieldWorkDispatch>();
    }

    [Fact]
    public void TheScheduledOrders_AreListedOnePageAtATime()
    {
        for (var i = 1; i <= FieldWorkDispatch.PageSize + 3; i++)
            _dispatch.Orders.Add(FakeFieldWorkDispatchClient.Order($"fw-{i:00}"));
        _dispatch.Orders.Add(FakeFieldWorkDispatchClient.Order("done", "Inspected"));

        var cut = RenderPage();

        _dispatch.Reads.Should().ContainSingle().Which.Should().Be(("Scheduled", 1, FieldWorkDispatch.PageSize));
        cut.FindAll("[data-test=dispatch-order]").Should().HaveCount(FieldWorkDispatch.PageSize);

        cut.FindAll("[data-test=pager] button")[1].Click();

        _dispatch.Reads.Last().Should().Be(("Scheduled", 2, FieldWorkDispatch.PageSize));
        cut.FindAll("[data-test=dispatch-order]").Should().HaveCount(3);
    }

    [Fact]
    public void AnotherState_IsReadFromItsFirstPage()
    {
        _dispatch.Orders.Add(FakeFieldWorkDispatchClient.Order("fw-1", "Dispatched"));
        var cut = RenderPage();

        cut.Find("#field-work-status").Change("Dispatched");

        _dispatch.Reads.Last().Should().Be(("Dispatched", 1, FieldWorkDispatch.PageSize));
        cut.FindAll("[data-test=dispatch-order]").Should().ContainSingle();
    }

    [Fact]
    public void ASelectedScheduledOrder_OffersItsDispatch_AndAnInspectedOneDoesNot()
    {
        _dispatch.Orders.Add(FakeFieldWorkDispatchClient.Order("fw-1"));
        _dispatch.Orders.Add(FakeFieldWorkDispatchClient.Order("done", "Inspected"));
        var cut = RenderPage();

        cut.Find("[data-order-id=fw-1]").Click();
        cut.FindAll("[data-test=open-dispatch]").Should().ContainSingle();

        cut.Find("#field-work-status").Change("");
        cut.Find("[data-order-id=done]").Click();
        cut.FindAll("[data-test=open-dispatch]").Should().BeEmpty();
        cut.Find("[data-test=not-dispatchable]").Should().NotBeNull();
    }

    [Fact]
    public void WithoutTheClient_ThePageIsUnavailable()
    {
        Render<FieldWorkDispatch>().Find("[data-test=dispatch-unavailable]").Should().NotBeNull();
    }

    [Fact]
    public void ACompletedOrder_ShowsItsInspection_AndAnInspectionLeavesANotice()
    {
        Services.AddSingleton<IFieldWorkInspectionClient>(new FakeInspectionClient());
        Services.AddSingleton<GeoAssets.Identity.Authorization.Services.IGeoAuthorizationService>(
            new PermissionsOnly(GeoAssets.Shared.Components.FieldWork.FieldWorkInspectionPanel.InspectPermission));
        _dispatch.Orders.Add(FakeFieldWorkDispatchClient.Order("fw-1", "Completed"));
        var cut = RenderPage();

        cut.Find("#field-work-status").Change("Completed");
        cut.Find("[data-order-id=fw-1]").Click();
        cut.FindAll("[data-test=open-dispatch]").Should().BeEmpty();
        cut.Find("[data-test=inspect]").Click();

        cut.Find("[data-test=dispatch-notice]").TextContent.Should().Be("fieldWorkInspection.inspected");
    }
}
