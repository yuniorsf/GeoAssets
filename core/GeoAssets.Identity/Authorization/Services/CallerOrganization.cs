using GeoAssets.Identity.Authorization.Models;

namespace GeoAssets.Identity.Authorization.Services;

/// <summary>
/// The caller's organization (XD01-492) — the one every check of a request agrees on: the authorization context's home
/// organization and its <see cref="Authentication.GeoClaimTypes.OrganizationId"/> claim, the organization resource checks
/// and the server's tenant scope. Resolved by <see cref="Resolve"/>, once per request, by
/// <see cref="GeoAuthorizationService.GetAuthorizationContextAsync"/>.
/// <list type="number">
///   <item>The token's organization claim, when the identity record names none or the same one.</item>
///   <item>Else the identity record's organization, when the user is active.</item>
///   <item>A token and an identity record naming <i>different</i> organizations resolve to none
///   (<see cref="CallerOrganizationSource.Mismatch"/>): the home roles and permissions were assigned in the recorded
///   organization, so a token must not move them to another.</item>
/// </list>
/// </summary>
/// <param name="OrganizationId">The organization, or null for none.</param>
/// <param name="Source">Where it came from.</param>
public sealed record CallerOrganization(Guid? OrganizationId, CallerOrganizationSource Source)
{
    /// <summary>No organization.</summary>
    public static CallerOrganization None { get; } = new(null, CallerOrganizationSource.None);

    /// <summary>
    /// The caller's organization from the token's organization claim (<see cref="Guid.Empty"/> = none) and the caller's
    /// identity record (null = not provisioned).
    /// </summary>
    public static CallerOrganization Resolve(Guid tokenOrganizationId, AppUser? user)
    {
        Guid? token = tokenOrganizationId == Guid.Empty ? null : tokenOrganizationId;
        Guid? recorded = user?.OrganizationId is { } id && id != Guid.Empty ? id : null;

        if (token is { } claimed)
        {
            return recorded is { } member && member != claimed
                ? new CallerOrganization(null, CallerOrganizationSource.Mismatch)
                : new CallerOrganization(claimed, CallerOrganizationSource.Token);
        }

        return recorded is { } membership && user!.IsActive
            ? new CallerOrganization(membership, CallerOrganizationSource.Membership)
            : None;
    }
}
