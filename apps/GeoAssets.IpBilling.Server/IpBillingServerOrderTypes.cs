using GeoAssets.IpBilling.Workflow;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Registry;

namespace GeoAssets.IpBilling.Server;

/// <summary>
/// The IP-billing order types as this host serves them on the chassis (XD01-562): their service orders are stored here, so
/// the generic service-order routes are mapped under <see cref="WorkflowRoutePrefix"/> — inside the gateway's
/// <c>/api/ip-billing/**</c> route, which forwards to this host unchanged — and each type is published to the kernel's
/// order-type registry with <see cref="ApiBaseRoute"/>, so the descriptor-routed clients list and re-read its orders here
/// instead of on the kernel.
/// </summary>
internal static class IpBillingServerOrderTypes
{
    /// <summary>The chassis' service-order and order-type routes' prefix on this host (<c>MapServiceOrdersApi</c>).</summary>
    public const string WorkflowRoutePrefix = "/api/ip-billing/workflow";

    /// <summary>The IP-billing order types' service-order collection as clients reach it through the gateway.</summary>
    public const string ApiBaseRoute = WorkflowRoutePrefix + "/service-orders";

    /// <summary>
    /// What this host publishes to the kernel's order-type registry: one descriptor per IP-billing order type
    /// (<see cref="IpBillingOrderTypes.All"/>, in that order) that <paramref name="registry"/> holds, routed to
    /// <see cref="ApiBaseRoute"/>, with its <see cref="OrderTypeDescriptor.TargetPolicy"/> and
    /// <see cref="OrderTypeDescriptor.TerminalStatuses"/> as the registry holds the type.
    /// </summary>
    public static IReadOnlyList<OrderTypeDescriptor> PublishedDescriptors(OrderTypeRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        return [.. IpBillingOrderTypes.All()
            .Select(t => registry.Find(t.Id))
            .OfType<OrderType>()
            .Select(Describe)];
    }

    private static OrderTypeDescriptor Describe(OrderType orderType) => new()
    {
        VerticalId = IpBillingPermissionContributor.IpBillingVerticalId,
        OrderTypeId = orderType.Id,
        DisplayNameKey = $"orderTypes.{orderType.Id}",
        ApiBaseRoute = ApiBaseRoute,
        TargetPolicy = orderType.TargetPolicy,
        TerminalStatuses = [.. orderType.States
            .Select(s => s.Key)
            .Where(status => ServiceOrderTransitions.IsTerminalState(orderType, status))],
    };
}
