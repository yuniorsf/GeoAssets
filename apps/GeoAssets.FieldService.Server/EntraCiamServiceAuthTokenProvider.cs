using GeoAssets.Identity.Authentication;
using Microsoft.Identity.Client;

namespace GeoAssets.FieldService.Server;

/// <summary>
/// Acquires app-only bearer tokens via MSAL.NET's client-credentials flow against the GeoAssets
/// Entra CIAM tenant, so this host can call another GeoAssets host (e.g. <c>GeoAssets.Server</c>)
/// authenticated as itself (XD01-299) — the service-identity counterpart to
/// <c>MsalGraphAccessTokenProvider</c>'s Graph token acquisition pattern already used elsewhere
/// in this system. <see cref="IConfidentialClientApplication"/> caches tokens in-memory for
/// their lifetime (MSAL.NET's default behavior), so callers can call
/// <see cref="GetAccessTokenAsync"/> on every outbound request without re-acquiring each time.
/// </summary>
internal sealed class EntraCiamServiceAuthTokenProvider : IServiceAuthTokenProvider
{
    private readonly IConfidentialClientApplication _app;
    private readonly string[] _scopes;

    /// <param name="options">The <c>"ServiceAuth"</c> section.</param>
    /// <param name="authority">
    /// The CIAM authority (<see cref="CiamAuthority"/>, XD01-452): the kernel accepts only its CIAM instance's issuer, so
    /// the token is never asked from <c>login.microsoftonline.com</c>.
    /// </param>
    public EntraCiamServiceAuthTokenProvider(ServiceAuthOptions options, Uri authority)
        : this(options, authority, httpClientFactory: null)
    {
    }

    /// <summary>As the public constructor, with MSAL's HTTP client given (tests).</summary>
    internal EntraCiamServiceAuthTokenProvider(ServiceAuthOptions options, Uri authority, IMsalHttpClientFactory? httpClientFactory)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(authority);

        Authority = authority;
        var builder = ConfidentialClientApplicationBuilder
            .Create(options.ClientId)
            .WithClientSecret(options.ClientSecret)
            .WithAuthority(authority);
        if (!options.InstanceDiscovery)
            builder = builder.WithInstanceDiscovery(false);
        if (httpClientFactory is not null)
            builder = builder.WithHttpClientFactory(httpClientFactory);
        _app = builder.Build();
        _scopes = [options.Scope];
    }

    /// <summary>The authority tokens are asked from: the CIAM instance followed by the tenant id.</summary>
    internal Uri Authority { get; }

    public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        var result = await _app.AcquireTokenForClient(_scopes)
            .ExecuteAsync(cancellationToken)
            .ConfigureAwait(false);
        return result.AccessToken;
    }
}
