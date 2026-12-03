using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.NeutralOperator.Server.Tests.Support;
using Microsoft.AspNetCore.Http;

namespace GeoAssets.Observability.Integration.Tests.Hosts;

/// <summary>
/// The kernel's caller identity for these tests: <c>GET /api/identity/me</c> answers the <see cref="TestIdentities"/> user of the
/// request's bearer token (organization, roles, permissions) — what the vertical host authorizes its own request with — and
/// every other check passes, so the kernel's own endpoints never get in the way of the hop under test.
/// </summary>
internal sealed class KernelCallerAuthorizationService(IHttpContextAccessor http) : IGeoAuthorizationService
{
    private static readonly DateTime Created = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public Task<bool> IsInRoleAsync(string roleName, CancellationToken ct = default) => Task.FromResult(true);

    public Task<bool> HasClaimAsync(string claimType, string? claimValue = null, CancellationToken ct = default) => Task.FromResult(true);

    public Task<bool> HasPermissionAsync(string permissionCode, CancellationToken ct = default) => Task.FromResult(true);

    public Task<bool> EvaluatePolicyAsync(string policyName, CancellationToken ct = default) => Task.FromResult(true);

    public Task<bool> EvaluatePolicyAsync(AppPolicy policy, CancellationToken ct = default) => Task.FromResult(true);

    public Task<AuthorizationContext> GetAuthorizationContextAsync(CancellationToken ct = default)
    {
        var token = BearerToken(http.HttpContext?.Request.Headers.Authorization.ToString());
        if (token is null || !TestIdentities.ByToken.TryGetValue(token, out var identity))
        {
            return Task.FromResult(new AuthorizationContext
            {
                User = new AppUser { Email = "service@example.test", DisplayName = "service", CreatedAt = Created },
                Roles = [],
                Claims = [],
                Permissions = [],
            });
        }

        return Task.FromResult(new AuthorizationContext
        {
            User = new AppUser
            {
                Id = identity.UserId,
                ExternalObjectId = identity.UserId.ToString("D"),
                Email = $"{token}@example.test",
                DisplayName = token,
                OrganizationId = identity.OrganizationId,
                CreatedAt = Created,
            },
            Roles = identity.Roles,
            Claims = [],
            Permissions = identity.Permissions,
        });
    }

    /// <summary>The token of an <c>Authorization: Bearer {token}</c> header; <c>null</c> without one.</summary>
    public static string? BearerToken(string? authorization) =>
        authorization is not null && authorization.StartsWith("Bearer ", StringComparison.Ordinal) ? authorization["Bearer ".Length..] : null;
}
