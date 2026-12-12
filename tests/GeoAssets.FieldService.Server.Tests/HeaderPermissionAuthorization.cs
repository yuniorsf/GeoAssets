using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Workflow.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace GeoAssets.FieldService.Server.Tests;

/// <summary>
/// XD01-655: the caller's permissions for a test host — the comma-separated <see cref="Header"/> of the request, every
/// permission when the request sends none (so a test about something else isn't refused), none when it sends it empty.
/// </summary>
internal sealed class HeaderPermissionAuthorization(IHttpContextAccessor http) : IGeoAuthorizationService
{
    public const string Header = "X-Test-Permissions";

    public static void AddTo(IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddGeoPermissionPolicies();
        services.AddScoped<IGeoAuthorizationService, HeaderPermissionAuthorization>();
    }

    public Task<bool> HasPermissionAsync(string permissionCode, CancellationToken ct = default)
    {
        var headers = http.HttpContext?.Request.Headers;
        if (headers is null || !headers.TryGetValue(Header, out var granted)) return Task.FromResult(true);

        return Task.FromResult(granted.ToString()
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Contains(permissionCode, StringComparer.Ordinal));
    }

    public Task<bool> IsInRoleAsync(string roleName, CancellationToken ct = default) => Task.FromResult(false);
    public Task<bool> HasClaimAsync(string claimType, string? claimValue = null, CancellationToken ct = default) => Task.FromResult(false);
    public Task<bool> EvaluatePolicyAsync(string policyName, CancellationToken ct = default) => Task.FromResult(false);
    public Task<bool> EvaluatePolicyAsync(AppPolicy policy, CancellationToken ct = default) => Task.FromResult(false);
    public Task<AuthorizationContext> GetAuthorizationContextAsync(CancellationToken ct = default) => throw new NotSupportedException();
}
