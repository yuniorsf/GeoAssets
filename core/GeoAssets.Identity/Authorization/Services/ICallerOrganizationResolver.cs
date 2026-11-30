namespace GeoAssets.Identity.Authorization.Services;

/// <summary>
/// The caller's organization (XD01-492) — <see cref="CallerOrganization.Resolve"/> over the token's organization claim and
/// the user's identity record — for the code that decides with it outside a policy: the tenant scope, the organization
/// resource checks, the organization requirement.
/// </summary>
public interface ICallerOrganizationResolver
{
    /// <summary>The authenticated caller's organization.</summary>
    /// <exception cref="UnauthorizedAccessException">No authenticated caller.</exception>
    Task<CallerOrganization> ResolveAsync(CancellationToken ct = default);
}
