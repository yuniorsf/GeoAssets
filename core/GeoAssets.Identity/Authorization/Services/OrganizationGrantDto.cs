using GeoAssets.Identity.Authorization.Models;

namespace GeoAssets.Identity.Authorization.Services;

/// <summary>
/// Wire shape of one <see cref="OrganizationGrant"/> on the kernel's generic grant routes (XD01-385,
/// <c>{prefix}/organization-grants</c>) — produced by <c>GeoAssets.Server</c>, consumed by the vertical hosts' REST client,
/// so the shape can't drift between them.
/// </summary>
public sealed record OrganizationGrantDto(
    Guid                  Id,
    Guid                  GranteeOrganizationId,
    Guid                  ResourceOrganizationId,
    string?               ResourceType,
    string?               ScopeId,
    IReadOnlyList<string> AllowedActions,
    string?               RequiredRole,
    DateTime?             ExpiresAt,
    string                GrantedBy,
    DateTime              GrantedAt,
    bool                  IsActive)
{
    /// <summary><see cref="OrganizationGrant.RequiresScopedRole"/> (XD01-326); false when the field is absent.</summary>
    public bool RequiresScopedRole { get; init; }

    /// <summary><see cref="OrganizationGrant.OrderTypeIds"/> (XD01-326); empty (every order type) when the field is absent.</summary>
    public IReadOnlyList<string> OrderTypeIds { get; init; } = [];

    /// <summary>
    /// <see cref="OrganizationGrant.Source"/> (XD01-411): one of <see cref="OrganizationGrantSources"/>;
    /// <see cref="OrganizationGrantSources.Service"/> when the field is absent.
    /// </summary>
    public string Source { get; init; } = OrganizationGrantSources.Service;

    /// <summary>
    /// <see cref="OrganizationGrant.ScopeName"/> (XD01-682): the human-readable name of <see cref="ScopeId"/> its issuer
    /// stored with the grant; null when none was given.
    /// </summary>
    public string? ScopeName { get; init; }

    /// <summary>The name of <see cref="GranteeOrganizationId"/>, resolved by the route that serves the grant (XD01-682); not stored.</summary>
    public string? GranteeOrganizationName { get; init; }

    /// <summary>The name of <see cref="ResourceOrganizationId"/>, resolved by the route that serves the grant (XD01-682); not stored.</summary>
    public string? ResourceOrganizationName { get; init; }

    /// <summary>
    /// The display name of the user <see cref="GrantedBy"/> names, resolved by the route that serves the grant (XD01-682);
    /// null when it names a service rather than a user. Not stored.
    /// </summary>
    public string? GrantedByDisplayName { get; init; }

    public static OrganizationGrantDto FromModel(OrganizationGrant grant)
    {
        ArgumentNullException.ThrowIfNull(grant);
        return new OrganizationGrantDto(
            grant.Id, grant.GranteeOrganizationId, grant.ResourceOrganizationId, grant.ResourceType, grant.ScopeId,
            [.. grant.AllowedActions], grant.RequiredRole, grant.ExpiresAt, grant.GrantedBy, grant.GrantedAt, grant.IsActive)
        {
            RequiresScopedRole = grant.RequiresScopedRole,
            OrderTypeIds = [.. grant.OrderTypeIds],
            Source = grant.Source,
            ScopeName = grant.ScopeName,
        };
    }
}
