using GeoAssets.Core.Interfaces;

namespace GeoAssets.Workflow.Hosting;

/// <summary>
/// A vertical host's <see cref="ITenantContext"/> (XD01-561) — what its tenant interceptors stamp each connection and
/// transaction with for row-level security: the caller's organization as the kernel answers it
/// (<see cref="KernelCallerOrganization"/>), so a row is written and read under the same organization the chassis' routes
/// decide on. A caller with none — or work outside a request, such as a saga sweeper or a broker consumer — resolves to the
/// organization this host's code entered in <paramref name="organizationScope"/> for the unit of work (never a header),
/// else <see cref="Guid.Empty"/>.
/// </summary>
public sealed class KernelTenantContext(KernelCallerOrganization caller, ITenantOrganizationScope? organizationScope = null) : ITenantContext
{
    public Guid CurrentOrganizationId =>
        caller.OrganizationId is { } own && own != Guid.Empty
            ? own
            : organizationScope?.OrganizationId ?? Guid.Empty;
}
