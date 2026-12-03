namespace GeoAssets.Testing.Oidc;

/// <summary>
/// A test caller (XD01-526): who a token says it is — data only, shared by the in-process harness and, later, the Compose
/// stack's <c>oidc-server-mock</c> users (XD01-531/533). <paramref name="Audience"/> is the API the persona normally calls;
/// <paramref name="OrganizationId"/> is carried as <see cref="OidcClaimTypes.OrganizationId"/> when set, and
/// <paramref name="TenantDomain"/> names the distributor silo the persona works in (<c>null</c> = the shared kernel).
/// <paramref name="IsApplication"/> marks an app-only (client-credentials) identity: no <c>scp</c>, <c>idtyp</c> <c>app</c>.
/// </summary>
public sealed record OidcPersona(
    string Name,
    string ObjectId,
    string Subject,
    string DisplayName,
    string Email,
    Guid? OrganizationId,
    string? TenantDomain,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> Scopes,
    string Audience,
    bool IsApplication = false)
{
    /// <summary>
    /// A copy with a new object id, subject and email (<c>local+{id}@domain</c>) — the same persona as a caller no other test
    /// has used, so identity records keyed or unique by those don't collide.
    /// </summary>
    public OidcPersona WithFreshIdentity()
    {
        var id = Guid.NewGuid();
        var at = Email.IndexOf('@', StringComparison.Ordinal);
        var email = at > 0 ? $"{Email[..at]}+{id:N}{Email[at..]}" : Email;
        return this with { ObjectId = id.ToString(), Subject = "sub-" + id.ToString("N"), Email = email };
    }
}
