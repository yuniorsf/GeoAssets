using GeoAssets.Core.Interfaces;

namespace GeoAssets.Workflow.Messaging.Testing;

/// <summary>
/// The tenant of a unit of work that has no caller — a broker consumer's, or a test acting as one: the organization entered
/// in its <see cref="ITenantOrganizationScope"/>, as both hosts' <c>HttpTenantContext</c> answer when no user is signed in.
/// </summary>
public sealed class OrganizationScopeTenantContext(ITenantOrganizationScope scope) : ITenantContext
{
    public Guid CurrentOrganizationId => scope.OrganizationId ?? Guid.Empty;
}
