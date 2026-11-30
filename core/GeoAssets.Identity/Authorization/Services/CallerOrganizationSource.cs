using GeoAssets.Identity.Authorization.Models;

namespace GeoAssets.Identity.Authorization.Services;

/// <summary>Where a <see cref="CallerOrganization"/> came from.</summary>
public enum CallerOrganizationSource
{
    /// <summary>Neither the token nor an active membership names one.</summary>
    None,

    /// <summary>The token's organization claim (<see cref="Authentication.ClaimMapping.OrganizationIdClaimTypes"/>).</summary>
    Token,

    /// <summary>The active user's identity record (<see cref="AppUser.OrganizationId"/>), the token naming none.</summary>
    Membership,

    /// <summary>The token and the identity record name different organizations: the caller has none.</summary>
    Mismatch,
}
