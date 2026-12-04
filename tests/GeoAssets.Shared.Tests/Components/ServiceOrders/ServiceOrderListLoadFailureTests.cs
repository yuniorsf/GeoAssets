using System.Net;
using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.Shared.Components.ServiceOrders;
using GeoAssets.Workflow.Orders;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.ServiceOrders;

/// <summary>
/// XD01-568 — <see cref="ServiceOrderList"/>: a failed read of the orders (a vertical's host down behind the gateway) keeps
/// the page up — no unhandled exception, a non-fatal message — and the next store change loads the list again.
/// </summary>
public sealed class ServiceOrderListLoadFailureTests : BunitContext
{
    private sealed class FlakyOrderRepository : IServiceOrderRepository
    {
        public Exception? Failure { get; set; }
        public List<IServiceOrder> Orders { get; } = [];

        public Task<IReadOnlyList<IServiceOrder>> GetAllAsync(CancellationToken ct = default) =>
            Failure is { } failure ? Task.FromException<IReadOnlyList<IServiceOrder>>(failure) : Task.FromResult<IReadOnlyList<IServiceOrder>>([.. Orders]);

        public void Add(IServiceOrder order)
        {
            Orders.Add(order);
            OrderAdded?.Invoke(this, order);
        }

        public Task<IServiceOrder?> GetByIdAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetRootsAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetChildrenAsync(string parentId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IServiceOrder?> GetParentAsync(string childId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetByStatusAsync(string status, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetByAssigneeAsync(string userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetByCreatorAsync(string userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetByOrderTypeAsync(string orderTypeId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetByDateRangeAsync(DateTime from, DateTime toExclusive, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetDispatchedToAsync(string targetId, DispatchTargetType targetType, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddAsync(IServiceOrder order, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateAsync(IServiceOrder order, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AppendDispatchAsync(string orderId, OrderDispatch dispatch, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AppendActionAsync(string orderId, OrderActionLog entry, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();


        public event EventHandler<IServiceOrder>? OrderAdded;
        public event EventHandler<IServiceOrder>? OrderUpdated { add { } remove { } }
        public event EventHandler<(IServiceOrder Order, string Previous)>? OrderStatusChanged { add { } remove { } }
        public event EventHandler<string>? OrderDeleted { add { } remove { } }
    }

    /// <summary>The routed repository's report of the sources its last merged reads left out (XD01-578).</summary>
    private sealed class FakeSourceAvailability : IWorkflowSourceAvailability
    {
        public IReadOnlyList<UnavailableWorkflowSource> Unavailable { get; set; } = [];
        public event Action? Changed { add { } remove { } }
    }

    private FlakyOrderRepository Arrange(Exception? failure, FakeSourceAvailability? sources = null)
    {
        var repository = new FlakyOrderRepository { Failure = failure };
        Services.AddSingleton<IServiceOrderRepository>(repository);
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsKeyLocalizer());
        if (sources is not null) Services.AddSingleton<IWorkflowSourceAvailability>(sources);
        return repository;
    }

    public static TheoryData<Exception> Failures() => new()
    {
        new HttpRequestException("Bad Gateway", null, HttpStatusCode.BadGateway),
        new HttpRequestException("Unauthorized", null, HttpStatusCode.Unauthorized),
        new HttpRequestException(HttpRequestError.ConnectionError, "TypeError: Failed to fetch"),
        new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout."),
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public void TheOrdersCannotBeRead_TheListSaysSo_InsteadOfFailingThePage(Exception failure)
    {
        Arrange(failure);

        var list = Render<ServiceOrderList>();

        var message = list.Find(".order-list-load-failed");
        message.TextContent.Should().Be("orders.loadFailed");
        message.GetAttribute("role").Should().Be("status");
        list.Find(".order-new-btn").Should().NotBeNull("creating an order is still offered");
    }

    [Fact]
    public void TheOrdersReadAgain_AfterAStoreChange_ShowsThem()
    {
        var repository = Arrange(new HttpRequestException("Bad Gateway", null, HttpStatusCode.BadGateway));
        var list = Render<ServiceOrderList>();
        list.Find(".order-list-load-failed");

        repository.Failure = null;
        repository.Add(new ServiceOrder { Id = "o-1", Title = "Pole 7", OrderTypeId = "inspection" });

        list.WaitForAssertion(() => list.FindAll(".order-list-load-failed").Should().BeEmpty());
        list.Find(".order-name").TextContent.Should().Be("Pole 7");
    }

    // ── XD01-578: a list that reached only some of the sources ───────────────

    [Fact]
    public void APartialList_ListsTheReachableSourcesOrders_AndNamesTheOthers()
    {
        var sources = new FakeSourceAvailability
        {
            Unavailable =
            [
                new UnavailableWorkflowSource("neutral-operator", WorkflowSourceRead.ServiceOrders),
                new UnavailableWorkflowSource("ip-billing", WorkflowSourceRead.OrderTypes),
            ],
        };
        var repository = Arrange(null, sources);
        repository.Orders.Add(new ServiceOrder { Id = "k-1", Title = "Kernel order", OrderTypeId = "inspection" });

        var list = Render<ServiceOrderList>();

        list.Find(".order-name").TextContent.Should().Be("Kernel order");
        var notice = list.Find(".order-list-sources-unavailable");
        notice.TextContent.Should().Be("orders.sourcesUnavailable[neutral-operator]", "only the sources the order lists left out are named");
        notice.GetAttribute("role").Should().Be("status");
        list.FindAll(".order-list-load-failed").Should().BeEmpty();
    }

    [Fact]
    public void ACompleteList_NamesNoSource()
    {
        Arrange(null, new FakeSourceAvailability { Unavailable = [new UnavailableWorkflowSource("neutral-operator", WorkflowSourceRead.OrderTypes)] });

        var list = Render<ServiceOrderList>();

        list.FindAll(".order-list-sources-unavailable").Should().BeEmpty();
    }

    [Fact]
    public void AFailedList_SaysItCouldNotBeLoaded_RatherThanNamingSources()
    {
        Arrange(
            new HttpRequestException("Bad Gateway", null, HttpStatusCode.BadGateway),
            new FakeSourceAvailability { Unavailable = [new UnavailableWorkflowSource("kernel", WorkflowSourceRead.ServiceOrders)] });

        var list = Render<ServiceOrderList>();

        list.Find(".order-list-load-failed");
        list.FindAll(".order-list-sources-unavailable").Should().BeEmpty();
    }

    [Fact]
    public void TheSourceAnswersAgain_TheNextReloadNamesNoSource()
    {
        var sources = new FakeSourceAvailability { Unavailable = [new UnavailableWorkflowSource("neutral-operator", WorkflowSourceRead.ServiceOrders)] };
        var repository = Arrange(null, sources);
        var list = Render<ServiceOrderList>();
        list.Find(".order-list-sources-unavailable");

        sources.Unavailable = [];
        repository.Add(new ServiceOrder { Id = "v-1", Title = "Pole work", OrderTypeId = "shared-use-pole-work" });

        list.WaitForAssertion(() => list.FindAll(".order-list-sources-unavailable").Should().BeEmpty());
    }
}
