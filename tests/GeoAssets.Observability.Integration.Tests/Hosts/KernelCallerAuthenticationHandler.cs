using System.Security.Claims;
using System.Text.Encodings.Web;
using GeoAssets.NeutralOperator.Server.Tests.Support;
using GeoAssets.Workflow.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GeoAssets.Observability.Integration.Tests.Hosts;

/// <summary>
/// The kernel's stand-in for the CIAM bearer validation: a caller token of <see cref="TestIdentities"/> (forwarded by the
/// vertical host) is that user; the vertical host's <see cref="FakeServiceAuthTokenProvider.Token"/> is a
/// <c>GeoAssets.ServiceCaller</c>. Any other request is not authenticated.
/// </summary>
internal sealed class KernelCallerAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "KernelCallerTest";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var token = KernelCallerAuthorizationService.BearerToken(Request.Headers.Authorization.ToString());
        Claim[]? claims = token switch
        {
            FakeServiceAuthTokenProvider.Token =>
                [new Claim("oid", "service-caller"), new Claim("roles", GeoAuthorizationHandler.ServiceCallerAppRole)],
            not null when TestIdentities.ByToken.TryGetValue(token, out var identity) =>
                [new Claim("oid", identity.UserId.ToString("D"))],
            _ => null,
        };
        if (claims is null) return Task.FromResult(AuthenticateResult.NoResult());

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName, "oid", "roles"));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }
}
