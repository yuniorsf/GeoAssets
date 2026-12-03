using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using GeoAssets.Testing.Oidc;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace GeoAssets.Server.Tests.Oidc;

/// <summary>
/// XD01-544: starts one host's real bearer validation — its own <c>AddGeoAssetsAuthentication</c> → its
/// <c>EntraCiamServerAuthenticationProvider</c> → Microsoft.Identity.Web/JwtBearer — pointed at an
/// <see cref="OidcTestServer"/> through <c>AzureAdCiam</c> settings only, behind one authenticated route, and mints a token
/// for that host's audience.
/// </summary>
internal static class BearerHosts
{
    private const string Route = "/whoami";

    /// <summary>A host by its <see cref="BearerHost"/> name — what a theory's data carries (the enum is internal).</summary>
    public static BearerHost Parse(string name) => Enum.Parse<BearerHost>(name);

    public static string AudienceOf(BearerHost host) => host switch
    {
        BearerHost.Kernel => OidcAudiences.Kernel,
        BearerHost.NeutralOperator => OidcAudiences.NeutralOperator,
        BearerHost.IpBilling => OidcAudiences.IpBilling,
        _ => throw new ArgumentOutOfRangeException(nameof(host), host, null),
    };

    /// <summary>A token of <see cref="OidcPersonas.KernelAdmin"/> for <paramref name="host"/>'s audience, signed with the active key.</summary>
    public static TestTokenBuilder TokenFor(OidcTestServer idp, BearerHost host) =>
        idp.Token(OidcPersonas.KernelAdmin).WithAudience(AudienceOf(host));

    /// <summary>Starts <paramref name="host"/>; <paramref name="lastKnownGoodLifetime"/> sets <c>AzureAdCiam:LastKnownGoodLifetime</c>.</summary>
    public static Task<IHost> StartAsync(OidcTestServer idp, BearerHost host, TimeSpan? lastKnownGoodLifetime = null)
    {
        var settings = new Dictionary<string, string?>(idp.CiamSettings(AudienceOf(host)), StringComparer.Ordinal);
        if (lastKnownGoodLifetime is { } lifetime)
            settings["AzureAdCiam:LastKnownGoodLifetime"] = lifetime.ToString("c", CultureInfo.InvariantCulture);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        return new HostBuilder()
            .ConfigureWebHost(webHost =>
            {
                webHost.UseTestServer();
                webHost.ConfigureServices(services =>
                {
                    services.AddRouting();
                    AddAuthentication(host, services, configuration);
                });
                webHost.Configure(app =>
                {
                    app.UseRouting();
                    app.UseAuthentication();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints => endpoints.MapGet(Route, (HttpContext context) => context.User.FindFirst("aud")?.Value));
                });
            })
            .StartAsync();
    }

    public static void AddAuthentication(BearerHost host, IServiceCollection services, IConfiguration configuration)
    {
        switch (host)
        {
            case BearerHost.Kernel:
                GeoAssets.Server.GeoAssetsAuthenticationExtensions.AddGeoAssetsAuthentication(services, configuration);
                break;
            case BearerHost.NeutralOperator:
                GeoAssets.NeutralOperator.Server.GeoAssetsAuthenticationExtensions.AddGeoAssetsAuthentication(services, configuration);
                break;
            case BearerHost.IpBilling:
                GeoAssets.IpBilling.Server.GeoAssetsAuthenticationExtensions.AddGeoAssetsAuthentication(services, configuration);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(host), host, null);
        }
    }

    public static async Task<HttpStatusCode> StatusAsync(IHost host, string token)
    {
        using var client = host.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.GetAsync(new Uri(Route, UriKind.Relative));
        return response.StatusCode;
    }

    /// <summary>
    /// Sends <paramref name="token"/> until it gets <paramref name="expected"/> or <paramref name="within"/> elapses, polling
    /// every 100 ms; returns the time it got it, or <see langword="null"/>.
    /// </summary>
    public static async Task<DateTimeOffset?> FirstAsync(IHost host, string token, HttpStatusCode expected, TimeSpan within)
    {
        var deadline = TimeProvider.System.GetUtcNow() + within;
        do
        {
            if (await StatusAsync(host, token) == expected) return TimeProvider.System.GetUtcNow();
            await Task.Delay(TimeSpan.FromMilliseconds(100), TimeProvider.System);
        }
        while (TimeProvider.System.GetUtcNow() < deadline);

        return null;
    }
}
