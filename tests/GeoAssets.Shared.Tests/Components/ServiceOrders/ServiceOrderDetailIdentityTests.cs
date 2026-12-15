using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.Shared.Components.ServiceOrders;
using GeoAssets.Shared.Services.OrderDetail;
using GeoAssets.Shared.Tests.TestSupport;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Rules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.ServiceOrders;

/// <summary>
/// XD01-684 — <see cref="ServiceOrderDetail"/> names people and organizations, never shows their raw ids: the order's own id
/// is a copy badge next to its title, its creator, assignee, each dispatch's target and dispatcher and each action's
/// performer are their names (or a localized fallback) followed by a badge carrying the whole id.
/// </summary>
public sealed class ServiceOrderDetailIdentityTests : BunitContext
{
    private const string OrderId = "5d8c1f3e-2b7a-4c9d-8e6f-1a2b3c4d5e6f";
    private const string CreatorId = "0a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d";
    private const string AssigneeId = "1b2c3d4e-5f6a-4b7c-8d9e-0f1a2b3c4d5e";
    private const string UserTargetId = "2c3d4e5f-6a7b-4c8d-9e0f-1a2b3c4d5e6f";
    private const string GroupTargetId = "3d4e5f6a-7b8c-4d9e-8f0a-2b3c4d5e6f70";
    private const string OrganizationTargetId = "4e5f6a7b-8c9d-4e0f-9a1b-3c4d5e6f7081";
    private const string PerformerId = "6f7a8b9c-0d1e-4f2a-8b3c-5d6e7f809102";

    private static readonly Guid Organization = new("a0a0a0a0-0000-4000-8000-000000000684");
    private static readonly WorkflowPrincipal Supervisor = new("sup-1", Organization.ToString(), ["Supervisor"], [], []);
    private static readonly DateTime At = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    public ServiceOrderDetailIdentityTests()
    {
        var registry = new OrderTypeRegistry();
        registry.Register(new OrderType { Id = "plain", DisplayName = "Plain" });
        Services.AddSingleton(registry);
        Services.AddSingleton(new ServiceOrderRules(registry));
        Services.AddSingleton<TimeProvider>(new FakeTimeProvider(new DateTimeOffset(At)));
        Services.AddSingleton<IServiceOrderRepository>(new RecordingOrderRepository());
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsKeyLocalizer());
        Services.AddIdBadgeServices();
        Services.AddOrderDetailPanels();
    }

    private static ServiceOrder Order(bool withNames) => new()
    {
        Id = OrderId,
        Title = "Replace pole P-12",
        OrderTypeId = "plain",
        Status = ServiceOrderStatus.Pending,
        CreatedBy = CreatorId,
        CreatedByName = withNames ? "Ana Planner" : null,
        AssignedTo = AssigneeId,
        AssignedToName = withNames ? "Bruno Field" : null,
        OrganizationId = Organization,
        OrganizationName = withNames ? "COELBA" : null,
        CreatedAt = At,
        Dispatches =
        [
            new OrderDispatch(UserTargetId, DispatchTargetType.User, CreatorId, At.AddMinutes(1))
            {
                TargetDisplayName = withNames ? "Carla Crew" : null,
                DispatchedByName = withNames ? "Ana Planner" : null,
            },
            new OrderDispatch(GroupTargetId, DispatchTargetType.Group, CreatorId, At.AddMinutes(2)),
            new OrderDispatch(OrganizationTargetId, DispatchTargetType.Organization, CreatorId, At.AddMinutes(3))
            {
                TargetDisplayName = withNames ? "BIMBO" : null,
                DispatchedByName = withNames ? "Ana Planner" : null,
            },
        ],
        ActionLog =
        [
            new OrderActionLog(OrderAction.Dispatch, PerformerId, At.AddMinutes(1)) { PerformedByName = withNames ? "Dora Dispatcher" : null },
            new OrderActionLog(OrderAction.Annotate, "bss-webhook", At.AddMinutes(4), Comment: "synced"),
        ],
    };

    private IRenderedComponent<ServiceOrderDetail> RenderDetail(ServiceOrder order) =>
        Render<ServiceOrderDetail>(p => p.Add(c => c.Order, order).Add(c => c.Principal, Supervisor));

    private static IElement Field(IRenderedComponent<ServiceOrderDetail> cut, string labelKey) =>
        cut.FindAll(".order-detail-fields > div")
            .Single(d => string.Equals(d.QuerySelector("label")?.TextContent.Trim(), labelKey, StringComparison.Ordinal));

    private static List<IElement> TimelineEntries(IRenderedComponent<ServiceOrderDetail> cut, int section) =>
        cut.FindAll("ul.order-timeline")[section].QuerySelectorAll("li").ToList();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NoRawGuid_ReachesTheVisibleText_WithOrWithoutNames(bool withNames)
    {
        var cut = RenderDetail(Order(withNames));

        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void TheHeader_CarriesTheOrdersIdAsACopyBadge_NextToItsTitle()
    {
        var cut = RenderDetail(Order(withNames: true));

        var header = cut.Find(".order-detail-header");
        header.TextContent.Should().Contain("Replace pole P-12");
        header.ShouldHaveIdBadgeFor(OrderId);
        header.QuerySelector(".entity-id-badge-text")!.TextContent.Should().Be("#5d8c1f3e");
    }

    [Fact]
    public void CreatorAndAssignee_AreTheirNames_EachWithABadgeOfTheirId()
    {
        var cut = RenderDetail(Order(withNames: true));

        var createdBy = Field(cut, "orders.createdBy");
        createdBy.QuerySelector(".entity-identity-label")!.TextContent.Should().Be("Ana Planner");
        createdBy.ShouldHaveIdBadgeFor(CreatorId);

        var assignedTo = Field(cut, "orders.assignedTo");
        assignedTo.QuerySelector(".entity-identity-label")!.TextContent.Should().Be("Bruno Field");
        assignedTo.ShouldHaveIdBadgeFor(AssigneeId);
    }

    [Fact]
    public void CreatorAndAssignee_WithoutNames_AreTheUnknownUserFallback_StillWithTheirBadges()
    {
        var cut = RenderDetail(Order(withNames: false));

        var createdBy = Field(cut, "orders.createdBy");
        createdBy.QuerySelector(".entity-identity-fallback")!.TextContent.Should().Be("common.unknownUser");
        createdBy.ShouldHaveIdBadgeFor(CreatorId);

        var assignedTo = Field(cut, "orders.assignedTo");
        assignedTo.QuerySelector(".entity-identity-fallback")!.TextContent.Should().Be("common.unknownUser");
        assignedTo.ShouldHaveIdBadgeFor(AssigneeId);
    }

    [Fact]
    public void AnUnassignedOrder_KeepsItsUnassignedText_AndNoBadge()
    {
        var order = Order(withNames: true);
        order.AssignedTo = null;
        order.AssignedToName = null;

        var cut = RenderDetail(order);

        var assignedTo = Field(cut, "orders.assignedTo");
        assignedTo.QuerySelectorAll(".entity-id-badge").Should().BeEmpty();
        assignedTo.TextContent.Should().NotContain("common.unknownUser");
    }

    [Fact]
    public void Dispatches_NameTheirTargetsAndDispatcher_EachWithABadge()
    {
        var cut = RenderDetail(Order(withNames: true));

        // Newest first: organization, group, user.
        var entries = TimelineEntries(cut, 0);
        entries.Should().HaveCount(3);

        entries[0].VisibleText().Should().Contain("BIMBO").And.Contain("Ana Planner");
        entries[0].ShouldHaveIdBadgeFor(OrganizationTargetId);
        entries[0].ShouldHaveIdBadgeFor(CreatorId, "the dispatcher's id is a badge too");

        entries[1].VisibleText().Should().Contain("serviceOrders.dispatch.unknownGroup", "a group target carries no name");
        entries[1].ShouldHaveIdBadgeFor(GroupTargetId);

        entries[2].VisibleText().Should().Contain("Carla Crew").And.Contain("Ana Planner");
        entries[2].ShouldHaveIdBadgeFor(UserTargetId);
    }

    [Fact]
    public void Dispatches_WithoutNames_FallBackByTheTargetsKind()
    {
        var cut = RenderDetail(Order(withNames: false));

        var entries = TimelineEntries(cut, 0);
        entries[0].VisibleText().Should().Contain("common.unknownOrganization");
        entries[0].ShouldHaveIdBadgeFor(OrganizationTargetId);
        entries[1].VisibleText().Should().Contain("serviceOrders.dispatch.unknownGroup");
        entries[2].VisibleText().Should().Contain("common.unknownUser");
        entries[2].ShouldHaveIdBadgeFor(UserTargetId);
        entries.Should().AllSatisfy(e => e.ShouldHaveIdBadgeFor(CreatorId));
    }

    [Theory]
    [InlineData(true, "Dora Dispatcher")]
    [InlineData(false, "common.unknownUser")]
    public void TheActionLog_NamesThePerformer_OrFallsBack_WithABadgeOfTheirId(bool withNames, string expected)
    {
        var cut = RenderDetail(Order(withNames));

        // Newest first: the webhook's annotation, then the dispatch.
        var entries = TimelineEntries(cut, 1);
        entries.Should().HaveCount(2);
        entries[1].VisibleText().Should().Contain(expected);
        entries[1].ShouldHaveIdBadgeFor(PerformerId);
    }

    [Fact]
    public void TheActionLog_ShowsANonGuidActorAsItIs()
    {
        var cut = RenderDetail(Order(withNames: false));

        var webhook = TimelineEntries(cut, 1)[0];
        webhook.VisibleText().Should().Contain("bss-webhook").And.NotContain("common.unknownUser");
    }
}
