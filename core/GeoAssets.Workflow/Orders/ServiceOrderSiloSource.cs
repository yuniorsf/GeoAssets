namespace GeoAssets.Workflow.Orders;

/// <summary>
/// A distributor silo a host takes service orders on (ADR-003, XD01-519): its tenant domain and the organization that owns
/// it — the distributor's one organization id, the same in the kernel and in the silo (D4, XD01-518).
/// </summary>
public sealed class ServiceOrderSiloSource
{
    /// <summary>The silo's tenant domain (e.g. <c>coelba.local</c>), the <c>X-Tenant-Domain</c> the gateway routes to it.</summary>
    public string TenantDomain { get; set; } = string.Empty;

    /// <summary>The organization that owns the silo: its <c>SILO_ORGANIZATION_ID</c>.</summary>
    public Guid OrganizationId { get; set; }
}
