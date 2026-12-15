using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;
using GeoAssets.NeutralOperator.Application.Occupancy;
using GeoAssets.NeutralOperator.Application.SharedUse;
using GeoAssets.NeutralOperator.Domain.Occupancy;
using GeoAssets.NeutralOperator.UI.Components.ServiceOrders;
using GeoAssets.Shared.Components.ServiceOrders;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.OrderTargets;
using GeoAssets.Shared.Tests.Services.OrderTargets;
using GeoAssets.Shared.Tests.TestSupport;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Rules;
using GeoAssets.Workflow.Targets;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.ServiceOrders;

/// <summary>
/// XD01-685 — <see cref="OrderTargetOccupancyPanel"/> never shows a target's raw feature id: the pole is its alias (else
/// <c>common.unnamedAsset</c>) in the occupancy editor it opens and in the "work saved" confirmation, the id reachable as a
/// copy badge.
/// </summary>
public sealed class OrderTargetOccupancyPanelIdentityTests : BunitContext
{
    private const string OrderId = "1f2a3b4c-5d6e-4f7a-8b8c-9d0e1f2a3b4c";
    private const string NamedFeature = "2a3b4c5d-6e7f-4a8b-9c9d-0e1f2a3b4c5d";
    private const string UnnamedFeature = "3b4c5d6e-7f8a-4b9c-8d0e-1f2a3b4c5d6e";

    private static readonly Guid Owner = new("4c5d6e7f-8a9b-4c0d-9e1f-2a3b4c5d6e7f");
    private static readonly WorkflowPrincipal Supervisor = new("sup-1", Owner.ToString(), ["Supervisor"], [], []);

    private readonly FakeTargetStore _store = new();
    private readonly FixedStaging _staging = new();

    public OrderTargetOccupancyPanelIdentityTests()
    {
        var registry = new OrderTypeRegistry();
        SharedUseOrderTypes.RegisterAll(registry);

        Services.AddSingleton<IJsonStringLocalizer>(new ArgsKeyLocalizer());
        Services.AddSingleton(registry);
        Services.AddSingleton<IServiceOrderTargetReader>(_store);
        Services.AddSingleton<IServiceOrderTargetWriter>(_store);
        Services.AddSingleton<IOrderOccupancyStagingService>(_staging);
        Services.AddSingleton(new OrderTargetMapStates(
            _store, new RecordingStateInterop(), new MapSelectionSet(), new FixedMapContext("map"), new CountingLogger<OrderTargetMapStates>()));
        Services.AddIdBadgeServices();

        _store.Add(Target(NamedFeature, "Poste P-3"), Target(UnnamedFeature, alias: null));
    }

    private static ServiceOrderTarget Target(string featureId, string? alias) => new()
    {
        Id = "t-" + featureId,
        OrderId = OrderId,
        FeatureId = featureId,
        AssetTypeId = "pole",
        Alias = alias,
        Status = OrderTargetStatus.Pending,
        AddedAt = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc),
        AddedBy = "planner-1",
        OrganizationId = Owner,
    };

    private IRenderedComponent<OrderTargetOccupancyPanel> RenderPanel() =>
        Render<OrderTargetOccupancyPanel>(p => p
            .Add(c => c.Order, new ServiceOrder { Id = OrderId, Title = "Pole work", OrderTypeId = SharedUseOrderTypes.PoleWorkId, OrganizationId = Owner })
            .Add(c => c.Principal, Supervisor)
            .Add(c => c.CanEdit, true)
            .Add(c => c.CanOpenOccupancy, true));

    private static IElement RowOf(IRenderedComponent<OrderTargetOccupancyPanel> cut, string featureId) =>
        cut.FindAll("table.order-targets-table tbody tr").Single(r => r.IdBadgesFor(featureId).Count > 0);

    private static void ClickRowAction(IRenderedComponent<OrderTargetOccupancyPanel> cut, string featureId, string key) =>
        RowOf(cut, featureId).QuerySelectorAll("button")
            .Single(b => string.Equals(b.TextContent.Trim(), key, StringComparison.Ordinal))
            .Click();

    [Fact]
    public void TheTargets_ShowNoRawFeatureId()
    {
        var cut = RenderPanel();

        cut.WaitForAssertion(() => cut.FindAll("table.order-targets-table tbody tr").Should().HaveCount(2));
        cut.ShouldShowNoRawGuid();
    }

    [Theory]
    [InlineData(UnnamedFeature, null, "common.unnamedAsset")]
    [InlineData(NamedFeature, "Poste P-3", "Poste P-3")]
    public void OpeningTheOccupancy_TitlesTheEditorByAliasOrFallback_NeverByTheRawFeatureId(string featureId, string? poleAlias, string expected)
    {
        _staging.View = View(featureId, poleAlias);
        var cut = RenderPanel();
        cut.WaitForAssertion(() => cut.FindAll("table.order-targets-table tbody tr").Should().HaveCount(2));

        ClickRowAction(cut, featureId, "occupancy.targets.open");

        cut.WaitForAssertion(() => cut.FindAll(".occupancy-editor").Should().ContainSingle());
        cut.ShouldShowNoRawGuid();
        var title = cut.Find(".occupancy-editor-title");
        title.VisibleText().Should().Contain(expected);
    }

    [Theory]
    [InlineData(UnnamedFeature, null, "common.unnamedAsset")]
    [InlineData(NamedFeature, "Poste P-3", "Poste P-3")]
    public async Task AWorkSave_ConfirmsByAliasOrFallback_NeverByTheRawFeatureId(string featureId, string? alias, string expected)
    {
        ComponentFactories.AddStub<OrderTargetWorkEditor>("<div class=\"work-editor-stub\"></div>");
        var cut = RenderPanel();
        cut.WaitForAssertion(() => cut.FindAll("table.order-targets-table tbody tr").Should().HaveCount(2));
        ClickRowAction(cut, featureId, "targetWork.open");
        var editor = cut.FindComponent<Bunit.TestDoubles.Stub<OrderTargetWorkEditor>>();

        await cut.InvokeAsync(() => editor.Instance.Parameters.Get(p => p.OnStored)
            .InvokeAsync(new OrderTargetWorkResult(Target(featureId, alias), Saved: true)));

        var saved = cut.Find(".order-target-work-saved");
        saved.ShouldShowNoRawGuid();
        saved.VisibleText().Should().Contain(expected);
    }

    private static TargetOccupancyView View(string featureId, string? poleAlias)
    {
        var current = OccupancyProjection.From(PoleOccupancy.Create(featureId, Owner, [], 1, default));
        return new TargetOccupancyView
        {
            OrderId = OrderId,
            TargetId = "t-" + featureId,
            PoleFeatureId = featureId,
            PoleAlias = poleAlias,
            PoleOwnerOrganizationId = Owner,
            CurrentVersion = 1,
            Current = current,
            Preview = current,
        };
    }

    private sealed class FixedStaging : IOrderOccupancyStagingService
    {
        public TargetOccupancyView View { get; set; } = null!;

        public Task<TargetOccupancyView> GetAsync(string orderId, string targetId, WorkflowPrincipal principal, CancellationToken ct) =>
            Task.FromResult(View);

        public Task<PagedResult<OccupancyChangeSetView>> GetPageAsync(
            string orderId, int page, int pageSize, OccupancyChangeSetStatus? status, WorkflowPrincipal principal, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<TargetOccupancyView> StageAsync(
            string orderId, string targetId, IReadOnlyCollection<OccupancyChange> changes, WorkflowPrincipal principal, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<bool> DiscardAsync(string orderId, string targetId, WorkflowPrincipal principal, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<int> DiscardAllAsync(string orderId, WorkflowPrincipal principal, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
