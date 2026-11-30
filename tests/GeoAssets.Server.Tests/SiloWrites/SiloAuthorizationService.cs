using System.Collections.Concurrent;
using GeoAssets.Identity.Authentication;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Services;

namespace GeoAssets.Server.Tests.SiloWrites;

/// <summary>
/// Answers the caller's authorization state from <see cref="Callers"/> by object id — the identity record's organization,
/// the home permissions and the permissions held on other organizations through a scoped role — so a test controls exactly
/// what <see cref="OrganizationResourceAccess"/> decides with. Every caller holds <c>features:read</c> at home (the tile and
/// read routes need it); an unknown caller holds nothing else and has no organization. The caller's
/// <see cref="AuthorizationContext.Organization"/> is resolved from the token's organization and that record exactly as
/// <see cref="GeoAuthorizationService"/> resolves it (XD01-492).
/// </summary>
internal sealed class SiloAuthorizationService(ICurrentUserAccessor currentUser) : IGeoAuthorizationService
{
    public const string ReadPermission = "features:read";

    public static ConcurrentDictionary<string, SiloCaller> Callers { get; } = new(StringComparer.Ordinal);

    public Task<bool> IsInRoleAsync(string roleName, CancellationToken ct = default) => Task.FromResult(true);
    public Task<bool> HasClaimAsync(string claimType, string? claimValue = null, CancellationToken ct = default) => Task.FromResult(true);
    public Task<bool> EvaluatePolicyAsync(string policyName, CancellationToken ct = default) => Task.FromResult(true);
    public Task<bool> EvaluatePolicyAsync(AppPolicy policy, CancellationToken ct = default) => Task.FromResult(true);

    public async Task<bool> HasPermissionAsync(string permissionCode, CancellationToken ct = default)
    {
        var context = await GetAuthorizationContextAsync(ct).ConfigureAwait(false);
        return context.HasPermission(permissionCode);
    }

    public async Task<AuthorizationContext> GetAuthorizationContextAsync(CancellationToken ct = default)
    {
        var caller = await currentUser.GetCurrentUserAsync(ct).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("No authenticated user in the current context.");
        var known = Callers.TryGetValue(caller.ExternalObjectId, out var record) ? record : new SiloCaller(null, []);

        var user = new AppUser
        {
            ExternalObjectId = caller.ExternalObjectId,
            Email = caller.ExternalObjectId + "@example.com",
            DisplayName = caller.ExternalObjectId,
            IsActive = true,
            OrganizationId = known.OrganizationId,
            CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        };

        return new AuthorizationContext
        {
            User = user,
            Roles = caller.ExternalRoles,
            Claims = [],
            Permissions = [ReadPermission, .. known.Permissions],
            ScopedPermissions = known.ScopedPermissions ?? new Dictionary<Guid, IReadOnlyList<string>>(),
            Organization = CallerOrganization.Resolve(caller.OrganizationId, user),
        };
    }
}
