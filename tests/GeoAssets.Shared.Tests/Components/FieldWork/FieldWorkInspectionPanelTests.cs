using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Shared.Components.FieldWork;
using GeoAssets.Shared.Services.FieldWork;
using GeoAssets.Shared.Tests.Components.ServiceOrders;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.FieldWork;

/// <summary>XD01-645: a completed order's BoQ lines and its inspection by a supervisor.</summary>
public sealed class FieldWorkInspectionPanelTests : BunitContext
{
    private readonly FakeInspectionClient _client = new();
    private readonly List<FieldWorkInspectionOutcome> _inspected = [];

    public FieldWorkInspectionPanelTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new KeyLocalizer());
        Services.AddSingleton<IFieldWorkInspectionClient>(_client);
    }

    private static FieldWorkOrderSummary Completed() => FakeFieldWorkDispatchClient.Order("fw-1", FieldWorkStatus.Completed) with
    {
        BoqLines = [new FieldWorkBoqLine("US-EL-014", 2m), new FieldWorkBoqLine("US-EL-020", 1.5m)],
    };

    private IRenderedComponent<FieldWorkInspectionPanel> RenderPanel(params string[] permissions)
    {
        Services.AddSingleton<IGeoAuthorizationService>(new PermissionsOnly(permissions));
        return Render<FieldWorkInspectionPanel>(p => p
            .Add(c => c.Order, Completed())
            .Add(c => c.OnInspected, EventCallback.Factory.Create<FieldWorkInspectionOutcome>(this, o => _inspected.Add(o))));
    }

    [Fact]
    public void TheBoqLines_AreListed()
    {
        var cut = RenderPanel(FieldWorkInspectionPanel.InspectPermission);

        cut.FindAll("[data-test=boq-lines] tbody tr").Should().HaveCount(2);
        cut.Find("[data-test=boq-lines]").TextContent.Should().Contain("US-EL-014").And.Contain("US-EL-020");
    }

    [Fact]
    public async Task ASupervisor_Inspects_UnderTheOrdersVersion_AndTheHostGetsWhatWasPosted()
    {
        var cut = RenderPanel(FieldWorkInspectionPanel.InspectPermission);

        await cut.Find("[data-test=inspect]").ClickAsync(new());

        _client.Inspections.Should().ContainSingle().Which.OrderId.Should().Be("fw-1");
        _client.Inspections[0].RowVersion.Should().Equal(1, 2);
        _inspected.Should().ContainSingle().Which.Should().Be(new FieldWorkInspectionOutcome(FieldWorkInspectionResult.Inspected, 12.5m, 125m, 2));
    }

    [Theory]
    [InlineData(FieldWorkInspectionResult.Stale, "fieldWorkInspection.stale")]
    [InlineData(FieldWorkInspectionResult.NotFound, "fieldWorkInspection.notFound")]
    public async Task ARefusedInspection_IsANotice(FieldWorkInspectionResult refusal, string text)
    {
        _client.Outcome = new FieldWorkInspectionOutcome(refusal);
        var cut = RenderPanel(FieldWorkInspectionPanel.InspectPermission);

        await cut.Find("[data-test=inspect]").ClickAsync(new());

        cut.Find("[data-test=inspection-refusal]").TextContent.Should().Be(text);
        _inspected.Should().BeEmpty();
    }

    [Fact]
    public async Task AnInspectionAlreadyDone_ShowsTheServersReason()
    {
        _client.Outcome = new FieldWorkInspectionOutcome(FieldWorkInspectionResult.Refused, Message: "Transition from 'Inspected' to 'Inspected' is not valid.");
        var cut = RenderPanel(FieldWorkInspectionPanel.InspectPermission);

        await cut.Find("[data-test=inspect]").ClickAsync(new());

        cut.Find("[data-test=inspection-refusal]").TextContent.Should().Contain("not valid");
    }

    [Fact]
    public void WithoutTheApprovalPermission_TheInspectionIsNotOffered()
    {
        var cut = RenderPanel();

        cut.FindAll("[data-test=inspect]").Should().BeEmpty();
        cut.Find("[data-test=inspect-not-allowed]").Should().NotBeNull();
    }
}
