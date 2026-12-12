using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Shared.Components.FieldWork;
using GeoAssets.Workflow.Orders;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.FieldWork;

/// <summary>XD01-642: the Field work list — every field-work page is reached from it by a tap.</summary>
public sealed class FieldWorkOrderListTests : BunitContext
{
    private sealed class KeyLocalizer : IJsonStringLocalizer
    {
        public string this[string key] => key;
        public string GetString(string key, params object[] args) => key;
        public event EventHandler LocalizationChanged { add { } remove { } }
    }

    public FieldWorkOrderListTests() => Services.AddSingleton<IJsonStringLocalizer>(new KeyLocalizer());

    private static ServiceOrder Order(string id, string status, string orderTypeId = "field-work", params GeoFeature[] features) => new()
    {
        Id = id,
        Title = $"Order {id}",
        OrderTypeId = orderTypeId,
        Status = status,
        Features = [.. features],
    };

    private static GeoFeature Feature(string id, string assetTypeId) => new() { Id = id, Properties = new() { AssetTypeId = assetTypeId } };

    private IRenderedComponent<FieldWorkOrderList> Render(IReadOnlyList<ServiceOrder> orders, Func<GeoFeature, bool>? isPole = null) =>
        Render<FieldWorkOrderList>(p =>
        {
            p.Add(c => c.Orders, orders);
            if (isPole is not null) p.Add(c => c.IsPole, isPole);
        });

    [Fact]
    public void EachOrderStillToBeWorked_OpensItsExecutionPage()
    {
        var cut = Render([Order("fw-b", FieldWorkStatus.Dispatched), Order("fw-a", FieldWorkStatus.InProgress)]);

        cut.FindAll("a[data-test=open-order]").Select(a => a.GetAttribute("href"))
            .Should().Equal("/field-work/execution/fw-a", "/field-work/execution/fw-b");
    }

    [Fact]
    public void FinishedOrders_AndOtherOrderTypes_AreNotOpened_OnlyTheFinishedAreCounted()
    {
        var cut = Render([
            Order("fw-open", FieldWorkStatus.EnRoute),
            Order("fw-inspected", FieldWorkStatus.Inspected),
            Order("fw-cancelled", FieldWorkStatus.Cancelled),
            Order("census-1", "Completed", orderTypeId: "pole-census-inspection"),
        ]);

        cut.FindAll("[data-order-id]").Select(e => e.GetAttribute("data-order-id")).Should().Equal("fw-open");
        cut.Find("[data-test=field-work-finished]").TextContent.Should().EndWith(": 2");
    }

    [Fact]
    public void AnOrdersPoles_OfferTheirCensus_AndItsOtherTargetsDoNot()
    {
        var order = Order("fw-1", FieldWorkStatus.OnSite, features: [Feature("pole-7", "neutral-pole"), Feature("box-2", "cto"), Feature("pole-7", "neutral-pole")]);

        var cut = Render([order], f => string.Equals(f.Properties.AssetTypeId, "neutral-pole", StringComparison.Ordinal));

        cut.FindAll("a[data-test=pole-census]").Select(a => a.GetAttribute("href")).Should().Equal("/field-work/pole-census/pole-7");
    }

    [Fact]
    public void WithoutAPoleTest_NoCensusIsOffered()
    {
        var cut = Render([Order("fw-1", FieldWorkStatus.OnSite, features: [Feature("pole-7", "neutral-pole")])]);

        cut.FindAll("a[data-test=pole-census]").Should().BeEmpty();
    }

    [Fact]
    public void NoOrders_SaysSo()
    {
        var cut = Render([]);

        cut.Find("[data-test=field-work-empty]").TextContent.Should().Contain("fieldWork.orders.empty");
    }

    [Fact]
    public void AFtthDropInstallOrder_IsListedAndOpensItsChecklist_AnActivatedOneIsOnlyCounted()
    {
        var cut = Render([
            Order("ftth-1", FtthDropInstallStatus.DropLaunch, FtthDropInstallOrderTypes.FtthDropInstallId),
            Order("ftth-2", FtthDropInstallStatus.Activated, FtthDropInstallOrderTypes.FtthDropInstallId),
        ]);

        cut.Find("a[data-test=open-order]").GetAttribute("href").Should().Be("/field-work/checklist/ftth-1");
        cut.Find("[data-test=field-work-finished]").TextContent.Should().EndWith(": 1");
    }

    [Fact]
    public void AnOrderIdIsEscapedInItsLink()
    {
        var cut = Render([Order("fw 1/2", FieldWorkStatus.Dispatched)]);

        cut.Find("a[data-test=open-order]").GetAttribute("href").Should().Be("/field-work/execution/fw%201%2F2");
    }
}
