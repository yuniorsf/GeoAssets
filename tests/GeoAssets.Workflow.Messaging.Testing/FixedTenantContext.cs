using GeoAssets.Core.Interfaces;

namespace GeoAssets.Workflow.Messaging.Testing;

/// <summary>One organization's tenant, for reading a catalog as that organization reads it.</summary>
public sealed class FixedTenantContext(Guid organizationId) : ITenantContext
{
    public Guid CurrentOrganizationId { get; } = organizationId;
}
