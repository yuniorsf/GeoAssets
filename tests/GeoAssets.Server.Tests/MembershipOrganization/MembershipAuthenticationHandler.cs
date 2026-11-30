using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GeoAssets.Server.Tests.MembershipOrganization;

/// <summary>
/// Signs the caller in as the object id of <see cref="CallerHeader"/>, with the roles of <see cref="RolesHeader"/> — no
/// organization claim, like an Entra CIAM token, unless <see cref="OrganizationHeader"/> names one (XD01-492): then the
/// token carries it as <see cref="OrganizationClaim"/>, which the host maps as its organization claim.
/// </summary>
internal sealed class MembershipAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "MembershipOrganizationTest";
    public const string CallerHeader = "X-Test-Caller";
    public const string RolesHeader = "X-Test-Roles";
    public const string OrganizationHeader = "X-Test-Organization";
    public const string OrganizationClaim = "test_organization_id";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(CallerHeader, out var caller))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var claims = new List<Claim> { new("oid", caller.ToString()), new(ClaimTypes.NameIdentifier, caller.ToString()) };
        if (Request.Headers.TryGetValue(RolesHeader, out var roles))
        {
            claims.AddRange(roles.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries).Select(role => new Claim(ClaimTypes.Role, role)));
        }

        if (Request.Headers.TryGetValue(OrganizationHeader, out var organization))
        {
            claims.Add(new Claim(OrganizationClaim, organization.ToString()));
        }

        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName)), SchemeName)));
    }
}
