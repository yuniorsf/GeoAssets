using GeoAssets.Core.Providers;

namespace GeoAssets.Workflow.Orders;

/// <summary>
/// The creation rules of a service order's feature source (ADR-003 D1, XD01-519), in one place so every host applies the
/// same ones. An order names no source (<see cref="ServiceOrder.SourceTenantDomain"/> null: the kernel's features) or one
/// distributor silo, and only on a host that takes orders on that silo, for the silo's owning organization.
/// </summary>
public static class ServiceOrderSource
{
    /// <summary>The source is not a host name (400).</summary>
    public const string InvalidCode = "orders.source-invalid";

    /// <summary>The host takes no orders on that source (422) — the kernel-hosted NeutralOperator module takes none.</summary>
    public const string UnsupportedCode = "orders.source-unsupported";

    /// <summary>The order's organization does not own the silo it names (403).</summary>
    public const string NotOwnedCode = "orders.source-not-owned";

    /// <summary>
    /// The order to store for a creation on a host that takes orders on <paramref name="silos"/> (none: kernel orders only):
    /// <paramref name="order"/> itself when it names no source, or a copy naming the silo with the spelling
    /// <paramref name="silos"/> lists it with (tenant domains match ignoring case). Run it after
    /// <see cref="ServiceOrderOrganization.ForCreation"/>, on the organization the order is stored under.
    /// </summary>
    /// <exception cref="ServiceOrderSourceException">
    /// The source is not a host name (<see cref="InvalidCode"/>), is not one of <paramref name="silos"/>
    /// (<see cref="UnsupportedCode"/>), or is owned by another organization than the order's (<see cref="NotOwnedCode"/>).
    /// </exception>
    public static ServiceOrder ForCreation(ServiceOrder order, IEnumerable<ServiceOrderSiloSource> silos)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(silos);

        var source = order.SourceTenantDomain;
        if (source is null) return order;

        if (!TenantDomain.IsValid(source))
            throw new ServiceOrderSourceException(order.Id, InvalidCode, source, "A service order's source must be a host name.");

        var silo = silos.FirstOrDefault(s => string.Equals(s.TenantDomain, source, StringComparison.OrdinalIgnoreCase))
            ?? throw new ServiceOrderSourceException(
                order.Id, UnsupportedCode, source, $"This host takes no service orders on the features of '{source}'.");

        if (silo.OrganizationId != order.OrganizationId)
        {
            throw new ServiceOrderSourceException(
                order.Id, NotOwnedCode, source, $"A service order on the features of '{source}' must belong to the organization that owns it.");
        }

        return string.Equals(silo.TenantDomain, source, StringComparison.Ordinal) ? order : order.CopyWithSource(silo.TenantDomain);
    }
}
