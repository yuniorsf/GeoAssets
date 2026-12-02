using GeoAssets.Workflow.Orders;

namespace GeoAssets.Workflow.Hosting;

/// <summary>
/// The distributor silos a host takes service orders on (ADR-003 D1, XD01-519), section <c>ServiceOrders</c>: each
/// <see cref="SiloSources"/> entry a silo's tenant domain and its owning organization. Bound only by a host that calls
/// <see cref="ServiceOrderSourceHostExtensions.AddServiceOrderSiloSources"/> (NeutralOperator.Server); any other host — the
/// kernel-hosted NeutralOperator module included — takes orders on the kernel's features only, and refuses an order naming
/// a source with <see cref="ServiceOrderSource.UnsupportedCode"/>.
/// </summary>
public sealed class ServiceOrderSourceOptions
{
    public const string SectionName = "ServiceOrders";

    public IList<ServiceOrderSiloSource> SiloSources { get; } = [];
}
