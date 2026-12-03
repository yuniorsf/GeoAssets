namespace GeoAssets.Testing.Oidc;

/// <summary>The claim types the test tokens carry (XD01-526) — Entra's shape, plus the organization claim.</summary>
public static class OidcClaimTypes
{
    public const string ObjectId = "oid";
    public const string Subject = "sub";
    public const string TenantId = "tid";
    public const string Version = "ver";
    public const string Name = "name";
    public const string PreferredUsername = "preferred_username";
    public const string Roles = "roles";
    public const string Scope = "scp";
    public const string AuthorizedParty = "azp";
    public const string IdentityType = "idtyp";
    public const string Audience = "aud";

    /// <summary>
    /// The organization claim of the test tokens. Entra CIAM emits none by default; a host reads it only where configured
    /// (the gateway's <c>RateLimiting:OrganizationIdClaimType</c>), the same type the gateway's own tests use.
    /// </summary>
    public const string OrganizationId = "org_id";
}
