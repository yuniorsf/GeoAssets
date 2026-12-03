namespace GeoAssets.Workflow.Hosting;

/// <summary>
/// The current request's organization as the kernel answers it for the caller's own token (XD01-561): the same
/// <c>AuthorizationContext.User.OrganizationId</c> <see cref="ServerWorkflowPrincipalFactory"/> builds the caller's
/// <c>WorkflowPrincipal</c> from — and the chassis' create route stamps a new order with — resolved once per request by
/// <see cref="KernelTenantContextExtensions.UseKernelCallerOrganization"/>. A vertical host has no identity database and
/// CIAM tokens carry no organization claim, so this, not a claim, is what its row-level security is stamped with
/// (<see cref="KernelTenantContext"/>). Scoped: one per request.
/// </summary>
public sealed class KernelCallerOrganization
{
    /// <summary>The caller's organization, or null when it has none or it was not resolved (yet).</summary>
    public Guid? OrganizationId { get; private set; }

    /// <summary>Whether <see cref="Resolve"/> ran for this request.</summary>
    public bool IsResolved { get; private set; }

    /// <summary>Records the kernel's answer; <see cref="Guid.Empty"/> is no organization. A later call replaces an earlier one.</summary>
    public void Resolve(Guid? organizationId)
    {
        OrganizationId = organizationId is { } id && id != Guid.Empty ? id : null;
        IsResolved = true;
    }
}
