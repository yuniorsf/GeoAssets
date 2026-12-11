using GeoAssets.Identity.Authentication;
using GeoAssets.Identity.Authorization.Services;
using Microsoft.AspNetCore.Components.Authorization;

namespace GeoAssets.MAUI.Services.Identity;

/// <summary>
/// <see cref="ICurrentUserAccessor"/> for GeoAssets.MAUI (XD01-52) — same shape as
/// <c>BlazorWasmCurrentUserAccessor</c>: reads the current user from
/// <see cref="AuthenticationStateProvider"/> (here, <see cref="MauiMsalAuthenticationStateProvider"/>)
/// via <see cref="ClaimMapping"/> rather than hardcoding Entra's claim shape.
/// <para>
/// XD01-639: a CIAM token carries no organization claim, so without one the user's organization is the kernel's answer
/// for the caller (<c>GET /api/identity/me</c> through <paramref name="kernelIdentity"/>, as the Web resolves it), which
/// is remembered on the device (<paramref name="organizations"/>) and used while the kernel can't be reached — a
/// technician working offline keeps their organization. A token claim, when there is one, is kept as it is.
/// </para>
/// </summary>
internal sealed class MauiCurrentUserAccessor(
    AuthenticationStateProvider authStateProvider,
    IGeoAuthorizationService? kernelIdentity = null,
    CallerOrganizationStore? organizations = null,
    ClaimMapping? claimMapping = null) : ICurrentUserAccessor
{
    private readonly ClaimMapping _claimMapping = claimMapping ?? ClaimMapping.EntraDefault;

    private CurrentUser? _cached;

    /// <summary>Returns the last authenticated user resolved by <see cref="GetCurrentUserAsync"/>.</summary>
    public CurrentUser? GetCurrentUser() => _cached;

    /// <summary>Resolves the current user from the live MSAL authentication state, with their organization.</summary>
    public async Task<CurrentUser?> GetCurrentUserAsync(CancellationToken ct = default)
    {
        var state = await authStateProvider.GetAuthenticationStateAsync();
        var user = _claimMapping.Map(state.User);
        if (user is not null && user.OrganizationId == Guid.Empty)
            user = user with { OrganizationId = await MembershipOrganizationAsync(user.ExternalObjectId, ct) };

        _cached = user;
        return _cached;
    }

    private async Task<Guid> MembershipOrganizationAsync(string externalObjectId, CancellationToken ct)
    {
        if (kernelIdentity is null)
            return Guid.Empty;

        try
        {
            var context = await kernelIdentity.GetAuthorizationContextAsync(ct);
            var organizationId = context.User.OrganizationId ?? Guid.Empty;
            if (organizations is not null)
                await organizations.SetAsync(externalObjectId, organizationId, ct);
            return organizationId;
        }
        catch (Exception ex) when (IsUnavailable(ex, ct))
        {
            return organizations is null ? Guid.Empty : await organizations.GetAsync(externalObjectId, ct) ?? Guid.Empty;
        }
    }

    // Offline, a kernel outage or a refused lookup (HttpRequestException), a timeout (a cancellation that isn't the
    // caller's own), an empty answer (InvalidOperationException) or one that isn't the kernel's JSON — e.g. a captive
    // portal's page (JsonException, NotSupportedException for its content type).
    private static bool IsUnavailable(Exception ex, CancellationToken ct) => ex switch
    {
        HttpRequestException or InvalidOperationException or System.Text.Json.JsonException or NotSupportedException => true,
        OperationCanceledException => !ct.IsCancellationRequested,
        _ => false,
    };
}
