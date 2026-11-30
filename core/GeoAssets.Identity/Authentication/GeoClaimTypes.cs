namespace GeoAssets.Identity.Authentication;

/// <summary>GeoAssets' own claim types, as <see cref="Authorization.Services.AuthorizationContext.Claims"/> carries them.</summary>
public static class GeoClaimTypes
{
    /// <summary>
    /// The caller's organization (XD01-492): the one <see cref="Authorization.Services.CallerOrganization"/> resolved — from
    /// the token's organization claim (<see cref="ClaimMapping.OrganizationIdClaimTypes"/>) or the user's membership — as a
    /// GUID string. Projected into the authorization context, so a <c>Claim</c> policy requirement and
    /// <c>HasClaimAsync</c> see the same organization the tenant scope and the resource checks do. Never read from the
    /// identity database: a stored claim of this type is ignored.
    /// </summary>
    public const string OrganizationId = "geoassets:organization_id";
}
