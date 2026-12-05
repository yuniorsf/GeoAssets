using System.Net;
using System.Text;
using FluentAssertions;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Rest.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Workflow.Rest.Tests.Routing;

/// <summary>
/// XD01-578: a root that fails — its host down behind the gateway (502), refusing the caller's token (401), refusing the
/// caller (403, XD01-602: IpBilling.Server to an ISP user) or not reachable at all — degrades only its own part of a merged read: the order types and the service-order lists keep the healthy
/// roots' answers, kernel first, and name the failing source; only when every root fails does the read fail.
/// </summary>
public sealed class DescriptorRoutedPartialMergeTests
{
    private const string VerticalType = "shared-use-pole-work";
    private const string VerticalSource = GatewayDouble.VerticalPath;

    /// <summary>How a failing root fails, as the theories name it: its gateway status, or 0 for a refused connection.</summary>
    private const int BadGateway = 502, Unauthorized = 401, Forbidden = 403, ConnectionRefused = 0;

    private static GatewayDouble TwoRoots() => new GatewayDouble()
        .Serves(GatewayDouble.KernelPath, GatewayDouble.Order("k1"), GatewayDouble.Order("k2"))
        .Serves(GatewayDouble.VerticalPath, GatewayDouble.Order("v1", VerticalType))
        .ServesTypes(GatewayDouble.KernelPath, "inspection", "maintenance")
        .ServesTypes(GatewayDouble.VerticalPath, VerticalType);

    private static GatewayDouble Failing(GatewayDouble gateway, string path, int failure) =>
        failure == ConnectionRefused ? gateway.Refuses(path) : gateway.Fails(path, (HttpStatusCode)failure);

    private static RoutedClients Clients(GatewayDouble gateway) => new(StubRoutes.WithVertical(VerticalType), gateway);

    // ── Service-order lists ───────────────────────────────────────────────────

    [Theory]
    [InlineData(BadGateway)]
    [InlineData(Unauthorized)]
    [InlineData(Forbidden)]
    [InlineData(ConnectionRefused)]
    public async Task GetAllAsync_WhenTheVerticalFails_ListsTheKernelsOrders_AndNamesTheVertical(int failure)
    {
        var clients = Clients(Failing(TwoRoots(), GatewayDouble.VerticalPath, failure));

        var orders = await clients.Orders.GetAllAsync();

        orders.Select(o => o.Id).Should().Equal("k1", "k2");
        clients.Availability.Unavailable.Should().Equal(new UnavailableWorkflowSource(VerticalSource, WorkflowSourceRead.ServiceOrders));
        var entry = clients.AvailabilityLog.Entries.Should().ContainSingle().Subject;
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Exception.Should().BeOfType<HttpRequestException>();
        entry.Message.Should().Contain(VerticalSource);
    }

    [Theory]
    [InlineData(BadGateway)]
    [InlineData(Unauthorized)]
    [InlineData(Forbidden)]
    [InlineData(ConnectionRefused)]
    public async Task GetAllAsync_WhenTheKernelFails_ListsTheVerticalsOrders_AndNamesTheKernel(int failure)
    {
        var clients = Clients(Failing(TwoRoots(), GatewayDouble.KernelPath, failure));

        var orders = await clients.Orders.GetAllAsync();

        orders.Select(o => o.Id).Should().Equal("v1");
        clients.Availability.Unavailable.Should().Equal(new UnavailableWorkflowSource(UnavailableWorkflowSource.KernelName, WorkflowSourceRead.ServiceOrders));
    }

    [Fact]
    public async Task EveryMergedList_IsPartial_WhenTheVerticalFails()
    {
        var clients = Clients(TwoRoots().Fails(GatewayDouble.VerticalPath, HttpStatusCode.BadGateway));
        var sut = clients.Orders;

        await sut.GetRootsAsync();
        await sut.GetByStatusAsync("Draft");
        await sut.GetByAssigneeAsync("u");
        await sut.GetByCreatorAsync("u");
        await sut.GetByDateRangeAsync(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc));
        await sut.GetDispatchedToAsync("t", DispatchTargetType.Organization);

        clients.AvailabilityLog.Entries.Should().HaveCount(6).And.OnlyContain(e => e.Level == LogLevel.Warning);
        clients.Availability.Unavailable.Should().ContainSingle().Which.Name.Should().Be(VerticalSource);
    }

    [Fact]
    public async Task APartialList_StillRemembersTheHealthyRootsOrders_SoTheirReadsAskOnlyThatRoot()
    {
        var gateway = TwoRoots().Fails(GatewayDouble.VerticalPath, HttpStatusCode.BadGateway);
        var sut = Clients(gateway).Orders;
        await sut.GetAllAsync();
        gateway.Requests.Clear();

        var order = await sut.GetByIdAsync("k2");

        order!.Id.Should().Be("k2");
        gateway.PathsOf(HttpMethod.Get).Should().Equal("/api/workflow/service-orders/k2");
    }

    [Fact]
    public async Task GetAllAsync_WhenEveryRootFails_Fails_WithTheKernelsFailure_AndNamesBoth()
    {
        var clients = Clients(TwoRoots().Fails(GatewayDouble.KernelPath, HttpStatusCode.Unauthorized).Refuses(GatewayDouble.VerticalPath));

        var act = () => clients.Orders.GetAllAsync();

        (await act.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        clients.Availability.Unavailable.Select(s => s.Name).Should().Equal(UnavailableWorkflowSource.KernelName, VerticalSource);
    }

    [Fact]
    public async Task GetAllAsync_WhenEveryRootAnswers403_Fails_WithTheKernels403_AndNamesBoth()
    {
        var clients = Clients(TwoRoots().Fails(GatewayDouble.KernelPath, HttpStatusCode.Forbidden).Fails(GatewayDouble.VerticalPath, HttpStatusCode.Forbidden));

        var act = () => clients.Orders.GetAllAsync();

        (await act.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        clients.Availability.Unavailable.Select(s => s.Name).Should().Equal(UnavailableWorkflowSource.KernelName, VerticalSource);
    }

    [Fact]
    public async Task GetAllAsync_WithASingleRootThatFails_Fails_AsBefore()
    {
        var clients = new RoutedClients(StubRoutes.KernelOnly(), TwoRoots().Fails(GatewayDouble.KernelPath, HttpStatusCode.BadGateway));

        var act = () => clients.Orders.GetAllAsync();

        (await act.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(HttpStatusCode.BadGateway);
    }

    [Fact]
    public async Task OnceTheVerticalAnswersAgain_TheNextListHasItsOrders_AndNamesNoSource()
    {
        var gateway = TwoRoots().Fails(GatewayDouble.VerticalPath, HttpStatusCode.BadGateway);
        var clients = Clients(gateway);
        var changes = 0;
        clients.Availability.Changed += () => changes++;
        await clients.Orders.GetAllAsync();
        await clients.Orders.GetAllAsync();

        gateway.Recovers(GatewayDouble.VerticalPath);
        var orders = await clients.Orders.GetAllAsync();

        orders.Select(o => o.Id).Should().Equal("k1", "k2", "v1");
        clients.Availability.Unavailable.Should().BeEmpty();
        changes.Should().Be(2, "raised when the vertical became unavailable and when it came back — not for the same outcome twice");
    }

    [Fact]
    public async Task TheCallersCancellation_IsNoRootsFailure_ItPropagates_AndNamesNothing()
    {
        using var cts = new CancellationTokenSource();
        var gateway = TwoRoots();
        gateway.OnRequest = uri => uri.AbsolutePath.StartsWith(GatewayDouble.VerticalPath, StringComparison.Ordinal) ? cts.CancelAsync() : Task.CompletedTask;
        var clients = Clients(gateway);

        var act = () => clients.Orders.GetAllAsync(cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        clients.Availability.Unavailable.Should().BeEmpty();
        clients.AvailabilityLog.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task AnAlreadyCancelledToken_Propagates_AndNamesNothing()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var clients = Clients(TwoRoots());

        var act = () => clients.OrderTypeRepository.GetAllAsync(cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        clients.Availability.Unavailable.Should().BeEmpty();
    }

    // ── Order types ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData(BadGateway)]
    [InlineData(Unauthorized)]
    [InlineData(Forbidden)]
    [InlineData(ConnectionRefused)]
    public async Task OrderTypes_WhenTheVerticalFails_AreTheKernels_AndNameTheVertical(int failure)
    {
        var clients = Clients(Failing(TwoRoots(), GatewayDouble.VerticalPath, failure));

        var types = await clients.OrderTypeRepository.GetAllAsync();

        types.Select(t => t.Id).Should().Equal("inspection", "maintenance");
        clients.Availability.Unavailable.Should().Equal(new UnavailableWorkflowSource(VerticalSource, WorkflowSourceRead.OrderTypes));
        clients.AvailabilityLog.Entries.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Warning);
    }

    [Theory]
    [InlineData(BadGateway)]
    [InlineData(Unauthorized)]
    [InlineData(Forbidden)]
    [InlineData(ConnectionRefused)]
    public async Task OrderTypes_WhenTheKernelFails_AreTheVerticals_AndNameTheKernel(int failure)
    {
        var clients = Clients(Failing(TwoRoots(), GatewayDouble.KernelPath, failure));

        var types = await clients.OrderTypeRepository.GetAllAsync();

        types.Select(t => t.Id).Should().Equal(VerticalType);
        clients.Availability.Unavailable.Should().Equal(new UnavailableWorkflowSource(UnavailableWorkflowSource.KernelName, WorkflowSourceRead.OrderTypes));
    }

    [Fact]
    public async Task OrderTypes_WhenEveryRootFails_Fail()
    {
        var clients = Clients(TwoRoots().Fails(GatewayDouble.KernelPath, HttpStatusCode.BadGateway).Fails(GatewayDouble.VerticalPath, HttpStatusCode.BadGateway));

        var act = () => clients.OrderTypeRepository.GetAllAsync();

        await act.Should().ThrowAsync<HttpRequestException>();
        clients.Availability.Unavailable.Should().HaveCount(2).And.OnlyContain(s => s.Read == WorkflowSourceRead.OrderTypes);
    }

    [Fact]
    public async Task OrderTypes_WhenEveryRootAnswers403_Fail_AndNameBoth()
    {
        var clients = Clients(TwoRoots().Fails(GatewayDouble.KernelPath, HttpStatusCode.Forbidden).Fails(GatewayDouble.VerticalPath, HttpStatusCode.Forbidden));

        var act = () => clients.OrderTypeRepository.GetAllAsync();

        (await act.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        clients.Availability.Unavailable.Should().Equal(
            new UnavailableWorkflowSource(UnavailableWorkflowSource.KernelName, WorkflowSourceRead.OrderTypes),
            new UnavailableWorkflowSource(VerticalSource, WorkflowSourceRead.OrderTypes));
    }

    [Fact]
    public async Task EachKindOfRead_KeepsItsOwnUnavailableSources()
    {
        var gateway = TwoRoots().Fails(GatewayDouble.VerticalPath, HttpStatusCode.BadGateway);
        var clients = Clients(gateway);
        await clients.OrderTypeRepository.GetAllAsync();

        gateway.Recovers(GatewayDouble.VerticalPath);
        await clients.Orders.GetAllAsync();

        clients.Availability.Unavailable.Should().Equal(
            [new UnavailableWorkflowSource(VerticalSource, WorkflowSourceRead.OrderTypes)],
            "a list that reached the vertical says nothing about the order types it failed to answer");
    }

    // ── By id ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(BadGateway)]
    [InlineData(Unauthorized)]
    [InlineData(ConnectionRefused)]
    public async Task AKernelOrder_AndItsChildren_AreRead_WhileTheVerticalFails(int failure)
    {
        var gateway = Failing(TwoRoots(), GatewayDouble.VerticalPath, failure);
        var sut = Clients(gateway).Orders;

        var order = await sut.GetByIdAsync("k1");
        var children = await sut.GetChildrenAsync("k1");

        order!.Id.Should().Be("k1");
        children.Should().BeEmpty();
        gateway.RequestUris.Should().OnlyContain(u => u.AbsolutePath.StartsWith(GatewayDouble.KernelPath, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(BadGateway)]
    [InlineData(Unauthorized)]
    [InlineData(ConnectionRefused)]
    public async Task AVerticalOrder_IsLocated_WhileTheKernelFails_AndTheFailureIsLogged(int failure)
    {
        var gateway = Failing(TwoRoots(), GatewayDouble.KernelPath, failure);
        var clients = Clients(gateway);

        var (root, order) = await clients.Locator.FindAsync("v1", default);

        root.Should().Be(GatewayDouble.Vertical);
        order!.Id.Should().Be("v1");
        clients.LocatorLog.Entries.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Warning);
        (await clients.Locator.LocateAsync("v1", default)).Should().Be(GatewayDouble.Vertical, "it is remembered");
    }

    [Fact]
    public async Task AnOrderNoHealthyRootReturns_FailsWithTheFailingRootsFailure_ForItMayBeThatRoots()
    {
        var clients = Clients(TwoRoots().Fails(GatewayDouble.KernelPath, HttpStatusCode.BadGateway));

        var act = () => clients.Locator.LocateAsync("ghost", default);

        (await act.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(HttpStatusCode.BadGateway);
    }

    // ── Source names ──────────────────────────────────────────────────────────

    [Fact]
    public async Task TheRegistrysRoutes_NameTheKernel_AndAVerticalRootByItsVerticals()
    {
        const string registry = """
            [
              { "verticalId": "neutral-operator", "orderTypeId": "shared-use-pole-work", "apiBaseRoute": "/api/v/neutral-operator/workflow/service-orders" },
              { "verticalId": "neutral-operator", "orderTypeId": "shared-use-cable", "apiBaseRoute": "/api/v/neutral-operator/workflow/service-orders" },
              { "verticalId": "kernel-hosted", "orderTypeId": "inspection", "apiBaseRoute": "/api/workflow/service-orders" }
            ]
            """;
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(registry, Encoding.UTF8, "application/json"),
        });
        var routes = new DescriptorOrderApiRoutes(new HttpClient(handler), GatewayDouble.Kernel, new FakeTimeProvider(), DescriptorOrderApiRoutes.DefaultRefreshInterval);
        IOrderApiRoutes sut = routes;

        sut.SourceNameOf(new Uri("http://gw/api/v/neutral-operator/workflow/")).Should().Be("/api/v/neutral-operator/workflow/", "before the registry is read");
        var roots = await sut.GetRootsAsync(default);

        roots.Select(sut.SourceNameOf).Should().Equal(UnavailableWorkflowSource.KernelName, "neutral-operator");
        sut.SourceNameOf(new Uri("http://gw/api/v/unknown/workflow/")).Should().Be("/api/v/unknown/workflow/");
    }

    [Fact]
    public void ARoutesStub_NamesTheKernel_AndAnyOtherRootByItsPath()
    {
        IOrderApiRoutes sut = StubRoutes.WithVertical();

        sut.SourceNameOf(GatewayDouble.Kernel).Should().Be(UnavailableWorkflowSource.KernelName);
        sut.SourceNameOf(GatewayDouble.Vertical).Should().Be(GatewayDouble.VerticalPath);
    }
}
