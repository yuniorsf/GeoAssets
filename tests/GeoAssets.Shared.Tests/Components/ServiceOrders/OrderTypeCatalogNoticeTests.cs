using Bunit;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Localization;
using GeoAssets.Shared.Components.ServiceOrders;
using GeoAssets.Shared.Interfaces;
using GeoAssets.Shared.Services;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Rules;
using GeoAssets.Workflow.Targets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.ServiceOrders;

/// <summary>
/// XD01-568 — <see cref="OrderTypeCatalogNotice"/>: where service orders are offered, it asks the host to load the server's
/// order types again, says so while they are unavailable (non-fatal, with a retry), and tells the page once they loaded so
/// the create form offers them.
/// </summary>
public sealed class OrderTypeCatalogNoticeTests : BunitContext
{
    private const string Notice = ".order-types-unavailable";

    private sealed class FakeCatalogState : IOrderTypeCatalogState
    {
        public OrderTypeCatalogStatus Status { get; set; }
        public IReadOnlyList<string> UnavailableSources { get; set; } = [];
        public event Action? StatusChanged;
        public int Loads { get; private set; }
        public CancellationToken LastToken { get; private set; }
        public Task Pending { get; set; } = Task.CompletedTask;

        public Task EnsureLoadedAsync(CancellationToken ct)
        {
            Loads++;
            LastToken = ct;
            return Pending.WaitAsync(ct);
        }

        public void Change(OrderTypeCatalogStatus status)
        {
            Status = status;
            StatusChanged?.Invoke();
        }
    }

    private FakeCatalogState Arrange(OrderTypeCatalogStatus status)
    {
        var state = new FakeCatalogState { Status = status };
        Services.AddSingleton<IOrderTypeCatalogState>(state);
        Services.AddSingleton<IJsonStringLocalizer>(new KeyLocalizer());
        return state;
    }

    [Fact]
    public void Unavailable_ShowsTheNotice_AndAsksForALoadWhenTheUiOpens()
    {
        var state = Arrange(OrderTypeCatalogStatus.Unavailable);

        var cut = Render<OrderTypeCatalogNotice>();

        state.Loads.Should().Be(1);
        var notice = cut.Find(Notice);
        notice.GetAttribute("role").Should().Be("status", "it is a notice, not an error");
        notice.TextContent.Should().Contain("orders.orderTypesUnavailable");
        cut.Find(".order-types-retry").TextContent.Trim().Should().Be("orders.orderTypesRetry");
    }

    [Fact]
    public void PartlyUnavailable_NamesTheSourcesWhoseTypesAreMissing_InsteadOfSayingOnlyTheBuiltInOnesAreOffered()
    {
        // XD01-578: the reachable sources' types loaded; only those of the failing ones are missing.
        var state = new FakeCatalogState { Status = OrderTypeCatalogStatus.Unavailable, UnavailableSources = ["neutral-operator", "ip-billing"] };
        Services.AddSingleton<IOrderTypeCatalogState>(state);
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsKeyLocalizer());

        var cut = Render<OrderTypeCatalogNotice>();

        var notice = cut.Find(Notice);
        notice.TextContent.Should().Contain("orders.orderTypesPartlyUnavailable[neutral-operator, ip-billing]");
        notice.TextContent.Should().NotContain("orders.orderTypesUnavailable");
        cut.Find(".order-types-retry").Should().NotBeNull();
    }

    [Fact]
    public void TheMissingSourcesChange_ReRendersTheNotice()
    {
        var state = new FakeCatalogState { Status = OrderTypeCatalogStatus.Unavailable };
        Services.AddSingleton<IOrderTypeCatalogState>(state);
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsKeyLocalizer());
        var cut = Render<OrderTypeCatalogNotice>();
        cut.Find(Notice).TextContent.Should().Contain("orders.orderTypesUnavailable");

        state.UnavailableSources = ["neutral-operator"];
        state.Change(OrderTypeCatalogStatus.Unavailable);

        cut.WaitForAssertion(() => cut.Find(Notice).TextContent.Should().Contain("orders.orderTypesPartlyUnavailable[neutral-operator]"));
    }

    [Theory]
    [InlineData(OrderTypeCatalogStatus.Loaded)]
    [InlineData(OrderTypeCatalogStatus.Pending)]
    public void NotUnavailable_ShowsNothing(OrderTypeCatalogStatus status)
    {
        Arrange(status);

        var cut = Render<OrderTypeCatalogNotice>();

        cut.Markup.Trim().Should().BeEmpty();
    }

    [Fact]
    public void AHostWithoutTheState_ShowsNothing()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new KeyLocalizer());

        var cut = Render<OrderTypeCatalogNotice>();

        cut.Markup.Trim().Should().BeEmpty();
    }

    [Fact]
    public void Retry_AsksForAnotherLoad()
    {
        var state = Arrange(OrderTypeCatalogStatus.Unavailable);
        var cut = Render<OrderTypeCatalogNotice>();

        cut.Find(".order-types-retry").Click();

        state.Loads.Should().Be(2);
        cut.Find(Notice).Should().NotBeNull("the load failed again");
    }

    [Fact]
    public void Retry_WhileALoadRuns_IsDisabled()
    {
        var state = Arrange(OrderTypeCatalogStatus.Unavailable);
        var load = new TaskCompletionSource();
        state.Pending = load.Task;

        var cut = Render<OrderTypeCatalogNotice>();

        cut.Find(".order-types-retry").HasAttribute("disabled").Should().BeTrue();
        load.SetResult();
        cut.WaitForAssertion(() => cut.Find(".order-types-retry").HasAttribute("disabled").Should().BeFalse());
    }

    [Fact]
    public void TheLoadSucceeds_HidesTheNotice_AndTellsThePage()
    {
        var state = Arrange(OrderTypeCatalogStatus.Unavailable);
        var loaded = 0;
        var cut = Render<OrderTypeCatalogNotice>(p => p.Add(c => c.OnLoaded, () => loaded++));

        state.Change(OrderTypeCatalogStatus.Loaded);   // a background retry, from another thread in the real loader

        cut.WaitForAssertion(() => cut.FindAll(Notice).Should().BeEmpty());
        loaded.Should().Be(1);
    }

    [Fact]
    public void TheLoadFailsWhileTheUiIsOpen_ShowsTheNotice()
    {
        var state = Arrange(OrderTypeCatalogStatus.Pending);
        var cut = Render<OrderTypeCatalogNotice>();
        cut.FindAll(Notice).Should().BeEmpty();

        state.Change(OrderTypeCatalogStatus.Unavailable);

        cut.WaitForAssertion(() => cut.Find(Notice).Should().NotBeNull());
    }

    [Fact]
    public async Task Closing_CancelsTheWait_AndStopsListening()
    {
        var state = Arrange(OrderTypeCatalogStatus.Unavailable);
        state.Pending = new TaskCompletionSource().Task;
        var loaded = 0;
        Render<OrderTypeCatalogNotice>(p => p.Add(c => c.OnLoaded, () => loaded++));

        await DisposeComponentsAsync();
        state.Change(OrderTypeCatalogStatus.Loaded);

        state.LastToken.IsCancellationRequested.Should().BeTrue();
        loaded.Should().Be(0);
    }

    [Fact]
    public void CreateForm_ReRenderedAfterTheLoad_OffersTheLoadedTypes()
    {
        var registry = new OrderTypeRegistry();
        registry.Register(new OrderType { Id = "inspection", DisplayName = "Inspection" });
        var selection = new MapSelectionSet();
        Services.AddSingleton(registry);
        Services.AddSingleton(new ServiceOrderRules(registry));
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton<IMapSelectionSet>(selection);
        Services.AddSingleton(new MapSelectionFenceMemory(selection));
        Services.AddSingleton<IAssetProvider>(new TestAssetProvider());
        Services.AddSingleton<IServiceOrderRepository>(new UnusedOrderRepository());
        Services.AddSingleton<IMapOrderFocus>(new UnusedMapOrderFocus());
        Services.AddSingleton<IJsonStringLocalizer>(new KeyLocalizer());
        Services.AddSingleton(NullLogger<ServiceOrderCreateForm>.Instance);
        var cut = Render<ServiceOrderCreateForm>(p => p.Add(c => c.Principal, new WorkflowPrincipal("user-1", null, [], [], [])));
        cut.FindAll("#order-type-select option").Select(o => o.GetAttribute("value")).Should().Equal("inspection");

        registry.Register(new OrderType
        {
            Id = "shared-use-pole-work",
            DisplayName = "Shared-use pole work",
            TargetPolicy = new OrderTargetPolicy { TargetAssetTypeIds = ["pole"] },
        });
        cut.Render();   // the page re-renders on the notice's OnLoaded

        cut.FindAll("#order-type-select option").Select(o => o.GetAttribute("value"))
            .Should().Equal("inspection", "shared-use-pole-work");
    }
}
