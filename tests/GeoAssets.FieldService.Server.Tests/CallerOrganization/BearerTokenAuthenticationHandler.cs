using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GeoAssets.FieldService.Server.Tests.CallerOrganization;

/// <summary>
/// Authenticates a request by its <c>Authorization: Bearer {token}</c> header against the callers the
/// <see cref="KernelIdentityStub"/> issued — the stand-in for the CIAM tenant's JWT validation (XD01-579). The token is also
/// what the host forwards to the kernel's identity routes, so the stub answers for the same caller. The principal carries
/// what such a token carries: <c>oid</c>, the organization claim <c>org_id</c> only when the token states one, and the
/// <c>GeoAssets.ServiceCaller</c> app role of an app-only token. A request without a known token is not authenticated (401).
/// </summary>
internal sealed class BearerTokenAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, KernelIdentityStub kernel)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "FieldServiceCallerTest";
    public const string ServiceCallerRole = "GeoAssets.ServiceCaller";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal) || !kernel.TryGetCaller(header["Bearer ".Length..], out var caller))
            return Task.FromResult(AuthenticateResult.NoResult());

        List<Claim> claims = [new Claim("oid", caller.UserId.ToString())];
        if (caller.TokenOrganization is { } organization) claims.Add(new Claim("org_id", organization.ToString()));
        if (caller.IsServiceCaller)
        {
            claims.Add(new Claim(ClaimTypes.Role, ServiceCallerRole));
            claims.Add(new Claim("roles", ServiceCallerRole));
        }

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }
}
