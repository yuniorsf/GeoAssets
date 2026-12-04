using GeoAssets.Core.Interfaces;
using GeoAssets.Identity.Authentication;

namespace GeoAssets.FieldService.Server.Tests;

/// <summary>
/// The tenant of the route tests that compose the routes over SQLite instead of booting the host: the organization claim of
/// the request's token (as mapped by the test's <see cref="ClaimMapping"/>), else <see cref="Guid.Empty"/> — a stand-in for
/// the host's <c>KernelTenantContext</c>, which takes the kernel's answer for the caller instead (XD01-579, covered over the
/// real host by <c>FieldServiceCallerOrganizationTests</c>).
/// </summary>
internal sealed class TokenClaimTenantContext(ICurrentUserAccessor currentUserAccessor) : ITenantContext
{
    public Guid CurrentOrganizationId => currentUserAccessor.GetCurrentUser()?.OrganizationId ?? Guid.Empty;
}
