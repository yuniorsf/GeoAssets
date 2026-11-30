using System.Globalization;
using GeoAssets.Identity.Authentication;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Repositories;

namespace GeoAssets.Identity.Authorization.Services;

/// <summary>
/// Default implementation of <see cref="IGeoAuthorizationService"/>.
///
/// Flow per authorization check:
///   1. Resolve current user via <see cref="ICurrentUserAccessor.GetCurrentUserAsync"/>
///   2. Look up <see cref="AppUser"/> by ExternalObjectId in the repository
///   3. If user not yet provisioned, JIT-provisions one now (XD01-88) — this is the only
///      provisioning path for the Rest backend, which has no client-side equivalent
///   4. Load claims from the DB / store; source roles from the external provider's roles
///      claim (<see cref="CurrentUser.ExternalRoles"/>, XD01-19) rather than the local
///      <c>UserRole</c> assignment table, then resolve each role name's permissions via
///      <see cref="IRoleRepository"/> — the permission taxonomy/policy engine stay local
///      (<see cref="AppRole"/>/<see cref="RolePermission"/>), only role *assignment* moves to
///      whichever provider is configured (see <see cref="IGeoAuthenticationProvider"/>, XD01-48).
///      The local <c>UserRole</c> table's home-scoped rows/repository methods are kept, unused
///      by this flow, as a rollback/dev-mode-fallback safety net rather than removed outright.
///      Its organization-scoped rows (XD01-325) are read here, into
///      <see cref="AuthorizationContext.ScopedRoles"/>/<see cref="AuthorizationContext.ScopedPermissions"/>
///      only — never into <see cref="AuthorizationContext.Roles"/>/<see cref="AuthorizationContext.Permissions"/>.
///   5. Evaluate the requested condition or policy
/// </summary>
public class GeoAuthorizationService(
    ICurrentUserAccessor   currentUserAccessor,
    IUserRepository        userRepository,
    IUserClaimRepository   claimRepository,
    IPolicyRepository      policyRepository,
    IRoleRepository        roleRepository,
    TimeProvider           timeProvider) : IGeoAuthorizationService
{
    private (string ExternalObjectId, IReadOnlyList<string> Roles, AuthorizationContext Context)? _cachedContext;
    private readonly Dictionary<string, AppPolicy> _policyCache = new(StringComparer.Ordinal);

    public async Task<bool> IsInRoleAsync(string roleName, CancellationToken ct = default)
    {
        var ctx = await GetAuthorizationContextAsync(ct).ConfigureAwait(false);
        return ctx.HasRole(roleName);
    }

    public async Task<bool> HasClaimAsync(string claimType, string? claimValue = null, CancellationToken ct = default)
    {
        var ctx = await GetAuthorizationContextAsync(ct).ConfigureAwait(false);
        return ctx.HasClaim(claimType, claimValue);
    }

    public async Task<bool> HasPermissionAsync(string permissionCode, CancellationToken ct = default)
    {
        var ctx = await GetAuthorizationContextAsync(ct).ConfigureAwait(false);
        return ctx.HasPermission(permissionCode);
    }

    public async Task<bool> EvaluatePolicyAsync(string policyName, CancellationToken ct = default)
    {
        if (!_policyCache.TryGetValue(policyName, out var policy))
        {
            policy = await policyRepository.GetByNameAsync(policyName, ct).ConfigureAwait(false)
                ?? throw new KeyNotFoundException($"Policy '{policyName}' not found.");
            _policyCache[policyName] = policy;
        }

        return await EvaluatePolicyAsync(policy, ct).ConfigureAwait(false);
    }

    public async Task<bool> EvaluatePolicyAsync(AppPolicy policy, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var ctx = await GetAuthorizationContextAsync(ct).ConfigureAwait(false);
        return Evaluate(policy, ctx);
    }

    public virtual async Task<AuthorizationContext> GetAuthorizationContextAsync(CancellationToken ct = default)
    {
        var current = await currentUserAccessor.GetCurrentUserAsync(ct).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("No authenticated user in the current context.");

        if (_cachedContext is { } cached
            && string.Equals(cached.ExternalObjectId, current.ExternalObjectId, StringComparison.Ordinal)
            && cached.Roles.SequenceEqual(current.ExternalRoles, StringComparer.Ordinal))
        {
            return cached.Context;
        }

        var user = await userRepository.GetByExternalObjectIdAsync(current.ExternalObjectId, ct).ConfigureAwait(false)
            ?? await ProvisionAsync(current, ct).ConfigureAwait(false);

        var claims = await claimRepository.GetByUserIdAsync(user.Id, ct).ConfigureAwait(false);
        var organization = CallerOrganization.Resolve(current.OrganizationId, user);

        // XD01-19: roles are sourced from the external provider's roles claim, not the local
        // UserRole assignment table. The permission each role name grants still resolves
        // against the local AppRole/RolePermission tables — a role name with no matching
        // local AppRole (not yet created by an admin) simply contributes no permissions,
        // rather than failing the whole lookup. Runs for a just-provisioned user too (not just
        // already-provisioned ones), so a brand-new caller's very first request already reflects
        // their real permissions instead of reporting an empty set until a second round-trip.
        var roles = current.ExternalRoles;
        var permissions = await roleRepository.GetPermissionsByRoleNamesAsync(roles, ct).ConfigureAwait(false);
        var (scopedRoles, scopedPermissions) = await LoadScopedAssignmentsAsync(user, ct).ConfigureAwait(false);

        var context = new AuthorizationContext
        {
            User        = user,
            Roles       = roles,
            Claims      = ContextClaims(claims, user, organization),
            Organization = organization,
            Permissions = permissions.Select(p => p.Code).Distinct(StringComparer.Ordinal).ToList(),
            ScopedRoles = scopedRoles,
            ScopedPermissions = scopedPermissions,
        };

        _cachedContext = (current.ExternalObjectId, roles, context);
        return context;
    }

    /// <summary>Creates the caller's <see cref="AppUser"/> on its first request (XD01-88).</summary>
    private Task<AppUser> ProvisionAsync(CurrentUser current, CancellationToken ct)
    {
        // JIT-provision (XD01-88): the WASM client-side path (UserProvisioningService)
        // never runs against this Server host, so this is the only place a Rest-backend
        // caller's AppUser row gets created. Mirrors UserProvisioningService.ProvisionAsync
        // field-for-field — OrganizationId stays null; org/role assignment happens
        // post-first-login via the existing admin UI (XD01-63), never resolved
        // automatically here (see XD01-49's resolution for why that's permanent, not a gap).
        // Concurrent first requests (a map's burst of tiles) all get here; the repository keeps one row and hands the
        // others the stored user (XD01-475).
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return userRepository.ProvisionAsync(new AppUser
        {
            ExternalObjectId = current.ExternalObjectId,
            Email            = current.Email,
            DisplayName      = current.DisplayName,
            CreatedAt        = now,
            LastLoginAt      = now,
        }, ct);
    }

    /// <summary>
    /// The stored claims plus the canonical <see cref="GeoClaimTypes.OrganizationId"/> claim of the caller's organization
    /// (XD01-492: resolved once per context — the token's claim, else the active membership, none on a mismatch). A stored claim of that type is dropped: the organization is never read from the identity database's
    /// claims.
    /// </summary>
    private static List<UserClaim> ContextClaims(IEnumerable<UserClaim> stored, AppUser user, CallerOrganization organization)
    {
        var claims = stored
            .Where(c => !string.Equals(c.Type, GeoClaimTypes.OrganizationId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (organization.OrganizationId is { } organizationId)
        {
            claims.Add(new UserClaim
            {
                UserId = user.Id,
                Type   = GeoClaimTypes.OrganizationId,
                Value  = organizationId.ToString("D", CultureInfo.InvariantCulture),
            });
        }
        return claims;
    }

    /// <summary>
    /// XD01-325: roles held on <i>other</i> organizations are local-only (never pushed to the
    /// identity provider), so unlike the home-scoped roles they do come from the local
    /// <c>UserRole</c> table. They are kept apart from <see cref="AuthorizationContext.Roles"/>/
    /// <see cref="AuthorizationContext.Permissions"/> and are only reachable through
    /// <see cref="AuthorizationContext.RolesOn"/>/<see cref="AuthorizationContext.PermissionsOn"/>.
    /// A row scoped to the user's own organization is dropped: there, the home-scoped set is the
    /// only source.
    /// </summary>
    private async Task<(Dictionary<Guid, IReadOnlyList<string>> Roles, Dictionary<Guid, IReadOnlyList<string>> Permissions)>
        LoadScopedAssignmentsAsync(AppUser user, CancellationToken ct)
    {
        var assignments = await userRepository.GetScopedRoleAssignmentsAsync(user.Id, ct).ConfigureAwait(false);

        var rolesByOrganization = assignments
            .Where(ur => ur.OrganizationId is { } organizationId && organizationId != user.OrganizationId)
            .ToLookup(ur => ur.OrganizationId.GetValueOrDefault(), ur => ur.Role);

        var roles = rolesByOrganization.ToDictionary(
            g => g.Key,
            g => (IReadOnlyList<string>)g.Select(r => r.Name).Distinct(StringComparer.Ordinal).ToList());
        var permissions = rolesByOrganization.ToDictionary(
            g => g.Key,
            g => (IReadOnlyList<string>)g.SelectMany(r => r.RolePermissions)
                                         .Select(rp => rp.Permission.Code)
                                         .Distinct(StringComparer.Ordinal)
                                         .ToList());

        return (roles, permissions);
    }

    // ── Policy evaluation engine ──────────────────────────────────────────────

    private static bool Evaluate(AppPolicy policy, AuthorizationContext ctx)
    {
        if (policy.Requirements.Count == 0)
            return true;

        var results = policy.Requirements.Select(req => EvaluateRequirement(req, ctx));

        return policy.Operator == PolicyOperator.All
            ? results.All(r => r)
            : results.Any(r => r);
    }

    private static bool EvaluateRequirement(PolicyRequirement req, AuthorizationContext ctx)
        => req.Type switch
        {
            RequirementType.Role       => ctx.HasRole(req.Value),
            RequirementType.Claim      => ctx.HasClaim(req.Value, req.ClaimValue),
            RequirementType.Permission => ctx.HasPermission(req.Value),
            _                          => false
        };
}
