using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GeoAssets.Observability.Integration.Tests.Hosts;

/// <summary>The IP-billing host's stand-in for the CIAM bearer validation: <see cref="IpBillingKernelStub.ManagerToken"/> is the reference manager.</summary>
internal sealed class IpBillingCallerAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "IpBillingCallerTest";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!string.Equals(Request.Headers.Authorization.ToString(), $"Bearer {IpBillingKernelStub.ManagerToken}", StringComparison.Ordinal))
            return Task.FromResult(AuthenticateResult.NoResult());

        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", IpBillingKernelStub.ManagerId.ToString("D"))], SchemeName));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }
}
