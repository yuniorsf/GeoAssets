namespace GeoAssets.Identity.Authentication;

/// <summary>The Entra app roles GeoAssets recognises on an access token's <c>roles</c> claim.</summary>
public static class GeoAppRoles
{
    /// <summary>
    /// A trusted internal service calling as itself (XD01-299) — a service principal's client-credentials token, no user
    /// behind it. The hosts authorize it (<c>GeoAuthorizationHandler.ServiceCallerAppRole</c>); the gateway gives a validated
    /// token holding it a rate-limit bucket of its own (XD01-584).
    /// </summary>
    public const string ServiceCaller = "GeoAssets.ServiceCaller";
}
