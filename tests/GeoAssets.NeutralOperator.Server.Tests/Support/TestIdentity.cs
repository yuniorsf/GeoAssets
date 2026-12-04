namespace GeoAssets.NeutralOperator.Server.Tests.Support;

/// <summary>Who a bearer token is: what the kernel's <c>/api/identity/me</c> answers for it.</summary>
internal sealed record TestIdentity(Guid UserId, Guid OrganizationId, IReadOnlyList<string> Roles, IReadOnlyList<string> Permissions)
{
    /// <summary>
    /// The organization claim the token itself carries (XD01-565): <c>null</c> = <see cref="OrganizationId"/>, the identity
    /// record's; <see cref="Guid.Empty"/> = none, as an Entra CIAM token.
    /// </summary>
    public Guid? TokenOrganizationId { get; init; }

    /// <summary>
    /// Whether the kernel refuses this token as naming another organization than the identity record — its
    /// <c>403 organization.mismatch</c> (XD01-492), as a kernel that maps the token's organization claim answers.
    /// </summary>
    public bool KernelRefusesAsMismatched { get; init; }

    /// <summary>The token's app roles, e.g. <c>GeoAssets.ServiceCaller</c> for an app-only token.</summary>
    public IReadOnlyList<string> AppRoles { get; init; } = [];
}
