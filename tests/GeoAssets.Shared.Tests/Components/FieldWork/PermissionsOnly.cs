using GeoAssets.Core.Models;
using GeoAssets.FieldService.Contractors;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Shared.Services.FieldWork;

namespace GeoAssets.Shared.Tests.Components.FieldWork;

/// <summary>XD01-645: an <see cref="IGeoAuthorizationService"/> holding exactly the given permissions.</summary>
internal sealed class PermissionsOnly(params string[] permissions) : IGeoAuthorizationService
{
    public Task<bool> HasPermissionAsync(string permissionCode, CancellationToken ct = default) =>
        Task.FromResult(permissions.Contains(permissionCode, StringComparer.Ordinal));

    public Task<bool> IsInRoleAsync(string roleName, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<bool> HasClaimAsync(string claimType, string? claimValue = null, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<bool> EvaluatePolicyAsync(string policyName, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<bool> EvaluatePolicyAsync(AppPolicy policy, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<AuthorizationContext> GetAuthorizationContextAsync(CancellationToken ct = default) =>
        Task.FromResult(new AuthorizationContext { User = new AppUser { CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) }, Roles = [], Claims = [], Permissions = permissions });
}
