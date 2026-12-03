using System.Text.Json;
using FluentAssertions;
using GeoAssets.IpBilling.Server;
using GeoAssets.IpBilling.Workflow;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Registry;
using Xunit;

namespace GeoAssets.Server.Tests;

/// <summary>
/// XD01-562: what IpBilling.Server publishes to the kernel's order-type registry — its three order types, each routed to its
/// own chassis routes under the gateway's <c>/api/ip-billing/</c> prefix, so the Web lists and re-reads them there.
/// </summary>
public sealed class IpBillingServerOrderTypesTests
{
    private static OrderTypeRegistry Registry()
    {
        var registry = new OrderTypeRegistry();
        IpBillingOrderTypes.RegisterAll(registry);
        return registry;
    }

    private static IReadOnlyList<OrderTypeDescriptor> Published() => IpBillingServerOrderTypes.PublishedDescriptors(Registry());

    [Fact]
    public void TheRoutes_AreUnderTheGatewaysIpBillingPrefix()
    {
        IpBillingServerOrderTypes.WorkflowRoutePrefix.Should().Be("/api/ip-billing/workflow");
        IpBillingServerOrderTypes.ApiBaseRoute.Should().Be("/api/ip-billing/workflow/service-orders");
    }

    [Fact]
    public void PublishedDescriptors_DescribeTheThreeOrderTypes_InTheirCanonicalOrder()
    {
        Published().Select(d => d.OrderTypeId).Should().Equal(IpBillingOrderTypes.All().Select(t => t.Id));
        Published().Select(d => d.OrderTypeId).Should().Equal(
            IpBillingOrderTypes.LevantamentoId, IpBillingOrderTypes.FiscalizacaoId, IpBillingOrderTypes.OficioId);
    }

    [Fact]
    public void PublishedDescriptors_NameTheIpBillingVertical_ItsDisplayNameKeys_AndIpBillingServersRoute()
    {
        foreach (var descriptor in Published())
        {
            descriptor.VerticalId.Should().Be(IpBillingPermissionContributor.IpBillingVerticalId);
            descriptor.DisplayNameKey.Should().Be($"orderTypes.{descriptor.OrderTypeId}");
            descriptor.ApiBaseRoute.Should().Be(IpBillingServerOrderTypes.ApiBaseRoute);
            descriptor.FeatureActions.Should().BeEmpty();
        }
    }

    [Fact]
    public void PublishedDescriptors_CarryEachTypesTerminalStatuses_AndTargetPolicy()
    {
        var registry = Registry();

        foreach (var descriptor in Published())
        {
            var orderType = registry.Get(descriptor.OrderTypeId);
            descriptor.TerminalStatuses.Should().Equal(
                orderType.States.Select(s => s.Key).Where(status => ServiceOrderTransitions.IsTerminalState(orderType, status)), descriptor.OrderTypeId);
            descriptor.TerminalStatuses.Should().NotBeEmpty(descriptor.OrderTypeId);
            if (orderType.TargetPolicy is null) descriptor.TargetPolicy.Should().BeNull(descriptor.OrderTypeId);
            else JsonSerializer.Serialize(descriptor.TargetPolicy).Should().Be(JsonSerializer.Serialize(orderType.TargetPolicy), descriptor.OrderTypeId);
        }
    }

    [Fact]
    public void PublishedDescriptors_PassTheKernelsValidation()
    {
        OrderTypeDescriptorValidation.FindProblem(IpBillingPermissionContributor.IpBillingVerticalId, Published()).Should().BeNull();
    }

    [Fact]
    public void PublishedDescriptors_OfARegistryMissingAType_DescribeOnlyTheTypesItHolds()
    {
        var registry = new OrderTypeRegistry();
        registry.Register(IpBillingOrderTypes.CreateOficio());
        registry.Register(IpBillingOrderTypes.CreateLevantamento());

        IpBillingServerOrderTypes.PublishedDescriptors(registry).Select(d => d.OrderTypeId)
            .Should().Equal(IpBillingOrderTypes.LevantamentoId, IpBillingOrderTypes.OficioId);
        IpBillingServerOrderTypes.PublishedDescriptors(new OrderTypeRegistry()).Should().BeEmpty();
    }

    [Fact]
    public void PublishedDescriptors_WithoutARegistry_Throws()
    {
        var act = () => IpBillingServerOrderTypes.PublishedDescriptors(null!);

        act.Should().Throw<ArgumentNullException>();
    }
}
