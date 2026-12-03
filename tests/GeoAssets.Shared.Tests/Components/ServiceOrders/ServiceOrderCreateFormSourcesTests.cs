using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Localization;
using GeoAssets.Shared.Components.ServiceOrders;
using GeoAssets.Shared.Interfaces;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.OrderTargets;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Rules;
using GeoAssets.Workflow.Selection.Strategies;
using GeoAssets.Workflow.Targets;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.ServiceOrders;

/// <summary>
/// bUnit coverage of the create form's selection sources (ADR-003 D3, XD01-522): a selection from one distributor silo
/// names it, a mixed one offers a picker with each source's count, the targets are planned from the picked source's ids
/// (or the remembered fence) and the order is created with that source; a source the server refuses is a notice.
/// </summary>
public sealed class ServiceOrderCreateFormSourcesTests : BunitContext
{
    private const string Coelba = "coelba.local";
    private const string Cemar = "cemar.local";
    private const string PoleWork = "pole-work";

    private static readonly WorkflowPrincipal Principal = new("planner-1", null, [], [], []);
    private static readonly double[][][] Fence = [[[-44.5, -2.75], [-44.0, -2.75], [-44.0, -2.25], [-44.5, -2.25], [-44.5, -2.75]]];

    private readonly RecordingOrderRepository _repository = new();
    private readonly MapSelectionSet _selection = new();

    /// <summary>Echoes each key with its arguments, so the tests read what the form formatted.</summary>
    private sealed class EchoLocalizer : IJsonStringLocalizer
    {
        public string this[string key] => key;
        public string GetString(string key, params object[] args) => string.Join('|', [key, .. args.Select(a => a.ToString())]);
        public event EventHandler LocalizationChanged { add { } remove { } }
    }

    private IRenderedComponent<ServiceOrderCreateForm> RenderForm(MapSelectionFenceMemory? fence = null)
    {
        var registry = new OrderTypeRegistry();
        registry.Register(new OrderType
        {
            Id = PoleWork,
            DisplayName = "Pole work",
            TargetPolicy = new OrderTargetPolicy { TargetAssetTypeIds = ["poles"] },
        });

        Services.AddSingleton(registry);
        Services.AddSingleton(new ServiceOrderRules(registry));
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton<IMapSelectionSet>(_selection);
        Services.AddSingleton(fence ?? new MapSelectionFenceMemory(_selection));
        Services.AddSingleton<IAssetProvider>(new TestAssetProvider());
        Services.AddSingleton<IServiceOrderRepository>(_repository);
        Services.AddSingleton<IMapOrderFocus>(new UnusedMapOrderFocus());
        Services.AddSingleton<IJsonStringLocalizer>(new EchoLocalizer());
        Services.AddSingleton(NullLogger<ServiceOrderCreateForm>.Instance);
        ComponentFactories.AddStub<OrderTargetSelectionPanel>();

        return Render<ServiceOrderCreateForm>(p => p
            .Add(c => c.Principal, Principal)
            .Add(c => c.FromSelection, true));
    }

    private void Select(params MapSelectionEntry[] entries) => _selection.Replace(entries);

    private void SelectMixed() => Select(
        new MapSelectionEntry("k1"),
        new MapSelectionEntry("c1", Coelba), new MapSelectionEntry("c2", Coelba), new MapSelectionEntry("c3", Coelba),
        new MapSelectionEntry("m1", Cemar), new MapSelectionEntry("m2", Cemar));

    private static async Task SaveAsync(IRenderedComponent<ServiceOrderCreateForm> cut, string? source = null)
    {
        if (source is not null)
            await cut.Find("#order-source-select").ChangeAsync(new ChangeEventArgs { Value = source });
        await cut.FindAll(".form-group").First(g => string.Equals(g.QuerySelector("label")?.TextContent, "orders.orderTitle", StringComparison.Ordinal))
            .QuerySelector("input")!.ChangeAsync(new ChangeEventArgs { Value = "Pole work" });
        await cut.Find("form").SubmitAsync();
    }

    private static OrderTargetSelectionPlan PlannedTargets(IRenderedComponent<ServiceOrderCreateForm> cut) =>
        cut.FindComponent<Stub<OrderTargetSelectionPanel>>().Instance.Parameters.Get(p => p.Plan);

    private static int PlannedCount(IRenderedComponent<ServiceOrderCreateForm> cut) =>
        cut.FindComponent<Stub<OrderTargetSelectionPanel>>().Instance.Parameters.Get(p => p.SelectedCount);

    // ── What the form shows ──────────────────────────────────────────────────

    [Fact]
    public void ASelectionFromOneSilo_NamesIt_WithNoPicker()
    {
        Select(new MapSelectionEntry("c1", Coelba), new MapSelectionEntry("c2", Coelba));

        var cut = RenderForm();

        cut.Find(".order-from-selection-source").TextContent.Should().Be($"orders.fromSelection.source|{Coelba}");
        cut.FindAll("#order-source-select").Should().BeEmpty();
    }

    [Fact]
    public void ASelectionFromTheKernelOnly_LooksAsBefore_NoSourceAndNoPicker()
    {
        Select(new MapSelectionEntry("k1"), new MapSelectionEntry("k2"));

        var cut = RenderForm();

        cut.FindAll(".order-from-selection-source").Should().BeEmpty();
        cut.FindAll("#order-source-select").Should().BeEmpty();
    }

    [Fact]
    public void AMixedSelection_OffersThePicker_EachSourceWithItsCount_PreselectingTheLargest()
    {
        SelectMixed();

        var cut = RenderForm();

        var picker = cut.Find("#order-source-select");
        picker.QuerySelectorAll("option").Select(o => (o.GetAttribute("value"), o.TextContent)).Should().Equal(
            ("", "orders.fromSelection.sourceOption|orders.fromSelection.sourceKernel|1"),
            (Cemar, $"orders.fromSelection.sourceOption|{Cemar}|2"),
            (Coelba, $"orders.fromSelection.sourceOption|{Coelba}|3"));
        picker.GetAttribute("value").Should().Be(Coelba);
        cut.FindAll(".order-from-selection-source").Should().BeEmpty();
    }

    [Fact]
    public async Task PickingASource_CountsOnlyItsIds_InTheOrderTypeOption()
    {
        SelectMixed();
        var cut = RenderForm();

        await cut.Find("#order-source-select").ChangeAsync(new ChangeEventArgs { Value = Cemar });

        cut.Find("#order-type-select option").TextContent.Should().Be("orders.fromSelection.typeOption|Pole work|2|2");
    }

    // ── What is created ──────────────────────────────────────────────────────

    [Fact]
    public async Task Saving_PlansThePickedSourcesIdsOnly_AndCreatesTheOrderOnThatSource()
    {
        SelectMixed();
        var cut = RenderForm();

        await SaveAsync(cut, Cemar);

        _repository.Added.Should().ContainSingle().Which.SourceTenantDomain.Should().Be(Cemar);
        var plan = PlannedTargets(cut);
        plan.IsFence.Should().BeFalse();
        plan.Parameters[IdentifierListSelectionStrategy.ValuesParameter].Should().BeEquivalentTo(new[] { "m1", "m2" });
        PlannedCount(cut).Should().Be(2);
        _selection.Ids.Should().HaveCount(6, "the pick does not change the map selection");
    }

    [Fact]
    public async Task PickingTheKernel_CreatesTheOrderWithNoSource_OnTheKernelsIds()
    {
        SelectMixed();
        var cut = RenderForm();

        await SaveAsync(cut, "");

        _repository.Added.Should().ContainSingle().Which.SourceTenantDomain.Should().BeNull();
        PlannedTargets(cut).Parameters[IdentifierListSelectionStrategy.ValuesParameter].Should().BeEquivalentTo(new[] { "k1" });
    }

    [Fact]
    public async Task ASelectionMadeByOneFence_SendsTheFence_ForThePickedSource()
    {
        var fence = new MapSelectionFenceMemory(_selection);
        SelectMixed();
        fence.Remember(Fence);
        var cut = RenderForm(fence);

        await SaveAsync(cut, Coelba);

        _repository.Added.Should().ContainSingle().Which.SourceTenantDomain.Should().Be(Coelba);
        var plan = PlannedTargets(cut);
        plan.IsFence.Should().BeTrue();
        plan.Parameters[PolygonFenceSelectionStrategy.RingsParameter].Should().BeSameAs(Fence);
        PlannedCount(cut).Should().Be(3);
    }

    [Fact]
    public async Task AnOrderNotMadeFromTheSelection_HasNoSource_EvenWithASiloSelection()
    {
        Select(new MapSelectionEntry("c1", Coelba));
        var cut = RenderForm();
        await cut.Find("#order-use-selection").ChangeAsync(new ChangeEventArgs { Value = false });

        await SaveAsync(cut);

        _repository.Added.Should().ContainSingle().Which.SourceTenantDomain.Should().BeNull();
    }

    // ── Refused sources ──────────────────────────────────────────────────────

    [Theory]
    [InlineData(ServiceOrderSource.NotOwnedCode, "orders.source.notOwned")]
    [InlineData(ServiceOrderSource.UnsupportedCode, "orders.source.unsupported")]
    [InlineData(ServiceOrderSource.InvalidCode, "orders.source.invalid")]
    public async Task ASourceTheServerRefuses_IsANotice_AndNothingIsPlanned(string code, string key)
    {
        Select(new MapSelectionEntry("c1", Coelba));
        _repository.AddFailure = new ServiceOrderSourceException("ord-1", code, Coelba, "refused");
        var cut = RenderForm();

        await SaveAsync(cut);

        cut.Find(".order-source-problem").TextContent.Should().Be($"{key}|{Coelba}");
        cut.FindComponents<Stub<OrderTargetSelectionPanel>>().Should().BeEmpty();
    }

    [Fact]
    public async Task ARefusalNamingNoSource_NamesTheSharedMap()
    {
        Select(new MapSelectionEntry("k1"));
        _repository.AddFailure = new ServiceOrderSourceException("ord-1", ServiceOrderSource.UnsupportedCode, null, "refused");
        var cut = RenderForm();

        await SaveAsync(cut);

        cut.Find(".order-source-problem").TextContent.Should().Be("orders.source.unsupported|orders.fromSelection.sourceKernel");
    }

    [Fact]
    public async Task PickingAnotherSource_ClearsTheRefusalNotice()
    {
        SelectMixed();
        _repository.AddFailure = new ServiceOrderSourceException("ord-1", ServiceOrderSource.NotOwnedCode, Coelba, "refused");
        var cut = RenderForm();
        await SaveAsync(cut, Coelba);
        cut.FindAll(".order-source-problem").Should().ContainSingle();

        await cut.Find("#order-source-select").ChangeAsync(new ChangeEventArgs { Value = Cemar });

        cut.FindAll(".order-source-problem").Should().BeEmpty();
    }
}
