using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Services;

namespace GeoAssets.Shared.Tests.Components.Map;

/// <summary>
/// An <see cref="IGeoAuthorizationService"/> holding <see cref="Permissions"/> (XD01-687's <c>MapWorkspace</c> tests):
/// <see cref="HasPermissionAsync"/> answers from them and counts the codes asked; the context carries them too. Every other
/// member throws.
/// </summary>
internal sealed class PermissionListAuthorization(params string[] permissions) : IGeoAuthorizationService
{
    public HashSet<string> Permissions { get; } = new(permissions, StringComparer.Ordinal);

    public List<string> Asked { get; } = [];

    public Task<bool> HasPermissionAsync(string permissionCode, CancellationToken ct = default)
    {
        Asked.Add(permissionCode);
        return Task.FromResult(Permissions.Contains(permissionCode));
    }

    public Task<AuthorizationContext> GetAuthorizationContextAsync(CancellationToken ct = default) =>
        Task.FromResult(new AuthorizationContext
        {
            User = new AppUser { Id = Guid.NewGuid(), Email = "map@example.test", DisplayName = "Map", CreatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc) },
            Roles = [],
            Claims = [],
            Permissions = [.. Permissions],
        });

    public Task<bool> IsInRoleAsync(string roleName, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<bool> HasClaimAsync(string claimType, string? claimValue = null, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<bool> EvaluatePolicyAsync(string policyName, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<bool> EvaluatePolicyAsync(AppPolicy policy, CancellationToken ct = default) => throw new NotSupportedException();
}
