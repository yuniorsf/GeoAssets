using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Components.ServiceOrders;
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
/// XD01-684 — a target is its alias (or <c>common.unnamedAsset</c>), never its raw feature id, in
/// <see cref="OrderTargetsTable"/>, <see cref="OrderTargetSelectionPanel"/> and <see cref="OrderTargetWorkEditor"/>; the
/// feature id stays reachable as a copy badge.
/// </summary>
public sealed class OrderTargetsIdentityTests : BunitContext
{
    private const string OrderId = "7a8b9c0d-1e2f-4a3b-8c4d-5e6f7a8b9c0d";
    private const string NamedFeature = "9c0d1e2f-3a4b-4c5d-8e6f-7a8b9c0d1e2f";
    private const string UnnamedFeature = "a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d";

    private static readonly WorkflowPrincipal Planner = new("planner-1", "org-1", ["Supervisor"], [], []);

    private readonly FakeTargetStore _store = new();
    private readonly RecordingClipboard _clipboard;

    public OrderTargetsIdentityTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsKeyLocalizer());
        Services.AddSingleton<IServiceOrderTargetReader>(_store);
        Services.AddSingleton<IServiceOrderTargetWriter>(_store);
        _clipboard = Services.AddIdBadgeServices();
    }

    private static ServiceOrderTarget Target(string featureId, string? alias) => new()
    {
        Id = Guid.NewGuid().ToString(),
        OrderId = OrderId,
        FeatureId = featureId,
        AssetTypeId = "b2c3d4e5-f6a7-4b8c-9d0e-1f2a3b4c5d6e",
        Alias = alias,
        Status = OrderTargetStatus.Pending,
        AddedAt = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc),
        AddedBy = "c3d4e5f6-a7b8-4c9d-8e0f-1a2b3c4d5e6f",
        OrganizationId = Guid.Empty,
    };

    // ── OrderTargetsTable ──────────────────────────────────────────────────────

    [Fact]
    public void Table_ShowsAliasesOrTheUnnamedFallback_NeverARawGuid_AndABadgePerFeatureId()
    {
        _store.Add(Target(NamedFeature, "Pole P-12"), Target(UnnamedFeature, alias: null));

        var cut = Render<OrderTargetsTable>(p => p.Add(c => c.OrderId, OrderId));

        cut.ShouldShowNoRawGuid();
        var rows = cut.FindAll("table.order-targets-table tbody tr");
        rows.Should().HaveCount(2);
        var named = rows.Single(r => r.IdBadgesFor(NamedFeature).Count > 0);
        named.QuerySelector("th .entity-identity-label")!.TextContent.Should().Be("Pole P-12");
        var unnamed = rows.Single(r => r.IdBadgesFor(UnnamedFeature).Count > 0);
        unnamed.QuerySelector("th .entity-identity-fallback")!.TextContent.Should().Be("common.unnamedAsset");
    }

    [Fact]
    public void Table_AnAliasThatIsItselfTheFeatureId_IsTheUnnamedFallback()
    {
        _store.Add(Target(NamedFeature, alias: NamedFeature));

        var cut = Render<OrderTargetsTable>(p => p.Add(c => c.OrderId, OrderId));

        cut.ShouldShowNoRawGuid();
        cut.Find("table.order-targets-table tbody th .entity-identity-fallback").TextContent.Should().Be("common.unnamedAsset");
    }

    [Fact]
    public void Table_CopyingABadge_CopiesTheWholeFeatureId()
    {
        _store.Add(Target(UnnamedFeature, alias: null));
        var cut = Render<OrderTargetsTable>(p => p.Add(c => c.OrderId, OrderId));

        cut.Find("table.order-targets-table tbody .entity-id-badge").Click();

        _clipboard.Copied.Should().Equal(UnnamedFeature);
    }

    // ── OrderTargetSelectionPanel ──────────────────────────────────────────────

    private sealed class PreviewingSelection(TargetSelectionPreview preview) : IOrderTargetSelectionService
    {
        public Task<TargetSelectionPreview> PreviewAsync(TargetSelectionRequest request, WorkflowPrincipal principal, CancellationToken ct) =>
            Task.FromResult(preview);

        public Task<TargetSelectionResult> ApplyAsync(TargetSelectionRequest request, WorkflowPrincipal principal, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    [Fact]
    public void SelectionPanel_PreviewRows_ShowAliasesOrTheUnnamedFallback_NeverARawGuid()
    {
        var preview = OrderTargetPreviewFactory.Preview(matched: 2) with
        {
            FirstPage = new PagedResult<ServiceOrderTarget>
            {
                Items = [Target(NamedFeature, "Pole P-12"), Target(UnnamedFeature, alias: null)],
                TotalCount = 2,
            },
        };
        Services.AddSingleton<IOrderTargetSelectionService>(new PreviewingSelection(preview));
        var plan = new OrderTargetSelectionPlan(
            "identifier-list", new Dictionary<string, object>(StringComparer.Ordinal), IsFence: false, IdentifierCount: 2);

        var cut = Render<OrderTargetSelectionPanel>(p => p
            .Add(c => c.Order, new ServiceOrder { Id = OrderId, Title = "Survey", OrderTypeId = "poles" })
            .Add(c => c.Principal, Planner)
            .Add(c => c.Plan, plan)
            .Add(c => c.SelectedCount, 2));

        cut.ShouldShowNoRawGuid();
        var rows = cut.FindAll(".order-selection-panel table tbody tr");
        rows.Should().HaveCount(2);
        rows[0].QuerySelector(".entity-identity-label")!.TextContent.Should().Be("Pole P-12");
        rows[0].ShouldHaveIdBadgeFor(NamedFeature);
        rows[1].QuerySelector(".entity-identity-fallback")!.TextContent.Should().Be("common.unnamedAsset");
        rows[1].ShouldHaveIdBadgeFor(UnnamedFeature);
    }

    // ── OrderTargetWorkEditor ──────────────────────────────────────────────────

    [Theory]
    [InlineData("Pole P-12", "Pole P-12")]
    [InlineData(null, "common.unnamedAsset")]
    [InlineData(UnnamedFeature, "common.unnamedAsset")]
    public void WorkEditor_TitlesTheTargetByAliasOrFallback_WithABadgeOfItsFeatureId(string? alias, string expected)
    {
        var target = Target(UnnamedFeature, alias);
        _store.Add(target);

        var cut = Render<OrderTargetWorkEditor>(p => p.Add(c => c.Target, target));

        cut.ShouldShowNoRawGuid();
        var title = cut.Find(".order-target-work-title");
        title.VisibleText().Should().Contain(expected);
        title.ShouldHaveIdBadgeFor(UnnamedFeature);
    }
}
