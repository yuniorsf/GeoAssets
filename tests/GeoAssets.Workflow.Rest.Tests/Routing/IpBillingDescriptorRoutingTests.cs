using System.Net;
using System.Text;
using FluentAssertions;
using GeoAssets.Workflow.Rest.Routing;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Workflow.Rest.Tests.Routing;

/// <summary>
/// XD01-562: the IP-billing order types, published with IpBilling.Server's own <c>ApiBaseRoute</c>, are listed and re-read
/// from that root on the gateway — never from the kernel's <c>/api/workflow/</c>, which stores none of them.
/// </summary>
public sealed class IpBillingDescriptorRoutingTests
{
    private const string Levantamento = "ip-levantamento";
    private const string IpBillingApiBaseRoute = "/api/ip-billing/workflow/service-orders";
    private const string IpBillingPath = "/api/ip-billing/workflow/";

    private static HttpResponseMessage Registry() => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            $$"""[ { "verticalId": "ip-billing", "orderTypeId": "{{Levantamento}}", "apiBaseRoute": "{{IpBillingApiBaseRoute}}" } ]""",
            Encoding.UTF8,
            "application/json"),
    };

    private static (DescriptorRoutedServiceOrderRepository Sut, GatewayDouble Gateway, FakeHttpMessageHandler RegistryHandler) Create()
    {
        var registryHandler = new FakeHttpMessageHandler(_ => Registry());
        var routes = new DescriptorOrderApiRoutes(
            new HttpClient(registryHandler), GatewayDouble.Kernel, new FakeTimeProvider(), DescriptorOrderApiRoutes.DefaultRefreshInterval);
        var gateway = new GatewayDouble()
            .Serves(GatewayDouble.KernelPath, GatewayDouble.Order("k1"))
            .Serves(IpBillingPath, GatewayDouble.Order("lev-1", Levantamento), GatewayDouble.Order("lev-2", Levantamento));
        return (new RoutedClients(routes, gateway).Orders, gateway, registryHandler);
    }

    [Fact]
    public async Task GetByOrderTypeAsync_OfAnIpBillingType_AsksIpBillingServersRootOnTheGateway()
    {
        var (sut, gateway, registry) = Create();

        var orders = await sut.GetByOrderTypeAsync(Levantamento, CancellationToken.None);

        orders.Select(o => o.Id).Should().Equal("lev-1", "lev-2");
        gateway.RequestUris.Should().Equal(new Uri($"{GatewayDouble.Origin}/api/ip-billing/workflow/service-orders/by-order-type/{Levantamento}"));
        gateway.RequestUris.Should().NotContain(u => u.AbsolutePath.StartsWith(GatewayDouble.KernelPath, StringComparison.Ordinal));
        registry.Requests.Should().ContainSingle().Which.RequestUri.Should().Be(new Uri($"{GatewayDouble.Origin}/api/registry/order-types"));
    }

    [Fact]
    public async Task GetByIdAsync_OfAnOrderListedByType_IsReadFromIpBillingServersRoot_WithoutAskingTheKernel()
    {
        var (sut, gateway, _) = Create();
        await sut.GetByOrderTypeAsync(Levantamento, CancellationToken.None);
        gateway.Requests.Clear();

        var order = await sut.GetByIdAsync("lev-2", CancellationToken.None);

        order!.Id.Should().Be("lev-2");
        order.OrderTypeId.Should().Be(Levantamento);
        gateway.RequestUris.Should().Equal(new Uri($"{GatewayDouble.Origin}/api/ip-billing/workflow/service-orders/lev-2"));
    }

    [Fact]
    public async Task GetByIdAsync_OfAnOrderNotYetListed_ProbesTheKernelThenFindsItOnIpBillingServersRoot()
    {
        var (sut, gateway, _) = Create();

        var order = await sut.GetByIdAsync("lev-1", CancellationToken.None);

        order!.Id.Should().Be("lev-1");
        gateway.PathsOf(HttpMethod.Get).Should().Equal(
            "/api/workflow/service-orders/lev-1", "/api/ip-billing/workflow/service-orders/lev-1");
    }
}
