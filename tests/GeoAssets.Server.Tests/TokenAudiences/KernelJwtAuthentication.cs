using GeoAssets.Testing.Oidc;
using Microsoft.Extensions.Configuration;

namespace GeoAssets.Server.Tests.TokenAudiences;

/// <summary>
/// The kernel's <c>AzureAdCiam</c> configuration of a test: its own <c>ClientId</c> and the <c>AdditionalAudiences</c> it accepts.
/// With an <paramref name="IdentityProvider"/> (XD01-526) the kernel is pointed at that local OpenID Connect provider and
/// downloads its keys itself; without one it trusts <see cref="LocalJwt"/>'s key (<see cref="TrustsLocalSigning"/>).
/// </summary>
internal sealed record KernelJwtAuthentication(IReadOnlyList<string?> AdditionalAudiences, OidcTestServer? IdentityProvider = null)
{
    /// <summary>Whether the kernel's JwtBearer options must be post-configured to trust <see cref="LocalJwt"/>'s key.</summary>
    public bool TrustsLocalSigning => IdentityProvider is null;

    public IConfiguration Configuration()
    {
        if (IdentityProvider is not null)
        {
            return new ConfigurationBuilder()
                .AddInMemoryCollection(IdentityProvider.CiamSettings(OidcAudiences.Kernel, AdditionalAudiences.OfType<string>()))
                .Build();
        }

        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["AzureAdCiam:Instance"] = "https://contoso.ciamlogin.com/",
            ["AzureAdCiam:TenantId"] = "00000000-0000-4000-8000-000000000390",
            ["AzureAdCiam:ClientId"] = LocalJwt.KernelAudience,
        };
        for (var i = 0; i < AdditionalAudiences.Count; i++)
            values[$"AzureAdCiam:{KernelAudiences.AdditionalAudiencesKey}:{i}"] = AdditionalAudiences[i];

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }
}
