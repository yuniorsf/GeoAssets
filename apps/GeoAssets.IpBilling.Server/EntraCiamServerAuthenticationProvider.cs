using GeoAssets.Identity.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Identity.Web;
using Microsoft.IdentityModel.Tokens;

namespace GeoAssets.IpBilling.Server;

/// <summary>
/// Default <see cref="IGeoAuthenticationProvider"/>: bearer-token validation against the
/// GeoAssets Entra External ID (CIAM) tenant, reading the <c>"AzureAdCiam"</c> section in
/// appsettings.json (<c>Instance</c>/<c>TenantId</c>/<c>ClientId</c>) — identical to
/// <c>GeoAssets.Server.EntraCiamServerAuthenticationProvider</c>/
/// <c>GeoAssets.FieldService.Server.EntraCiamServerAuthenticationProvider</c>, duplicated here
/// rather than shared, matching this codebase's existing per-host bootstrap convention (XD01-177
/// closes the gap <c>GeoAssets.FieldService.Server</c>'s own copy of this file used to flag —
/// this host previously registered no authentication at all). Internal: hosts depend on
/// <see cref="IGeoAuthenticationProvider"/>, not this concrete type.
/// <para>
/// <c>AzureAdCiam:LastKnownGoodLifetime</c> (XD01-544, default 5 minutes, see <see cref="LastKnownGoodLifetime"/>) bounds
/// how long a signing key retired from the JWKS still validates, as on the kernel.
/// </para>
/// </summary>
internal sealed class EntraCiamServerAuthenticationProvider : IGeoAuthenticationProvider
{
    public void AddAuthentication(IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection("AzureAdCiam");
        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddMicrosoftIdentityWebApi(section);

        var lastKnownGoodLifetime = LastKnownGoodLifetime.Resolve(section);
        services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, jwtBearer =>
        {
            if (jwtBearer.ConfigurationManager is BaseConfigurationManager configurationManager)
                configurationManager.LastKnownGoodLifetime = lastKnownGoodLifetime;
        });
    }
}
