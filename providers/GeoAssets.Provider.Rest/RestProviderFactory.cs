using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Providers;
using Microsoft.Extensions.Http;

namespace GeoAssets.Provider.Rest;

/// <summary>
/// Creates a <see cref="RestAssetProvider"/>
/// connecting to a remote GeoAssets REST API.
///
/// The connection string must be the API base URL, e.g.
/// <c>http://localhost:5000/api/geoassets</c>.
/// The factory loads the full dataset from the server on creation.
/// </summary>
public sealed class RestProviderFactory
{
    private readonly IHttpClientFactory _httpFactory;

    public RestProviderFactory(IHttpClientFactory httpFactory) => _httpFactory = httpFactory;

    /// <summary>Creates a provider without loading initial data. Prefer <see cref="CreateAsync"/>.</summary>
    public IAssetProvider Create(string connectionString)
    {
        ArgumentNullException.ThrowIfNull(connectionString);
        var client = BuildClient(connectionString);
        return new RestAssetProvider(client);
    }

    /// <summary>Creates a provider and fetches the full dataset from the API.</summary>
    public Task<IAssetProvider> CreateAsync(string connectionString, CancellationToken ct = default) =>
        CreateAsync(connectionString, tenantDomain: null, ct);

    /// <summary>
    /// Creates a provider of the distributor silo <paramref name="tenantDomain"/> (XD01-484) — every request of its own
    /// client carries <see cref="TenantDomain.Header"/>, so the gateway routes it to that silo — and loads what a silo
    /// entry needs (<see cref="RestAssetProvider.InitializeAsync"/>). A null domain is the kernel, as
    /// <see cref="CreateAsync(string, CancellationToken)"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The domain is not a host name (<see cref="TenantDomain.IsValid"/>).</exception>
    /// <exception cref="InvalidOperationException">The server is rate-limited, unavailable or timed out, or answered
    /// something that is not the JSON expected (XD01-545) — the original exception its inner one.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled.</exception>
    public async Task<IAssetProvider> CreateAsync(string connectionString, string? tenantDomain, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connectionString);
        if (tenantDomain is not null && !TenantDomain.IsValid(tenantDomain))
            throw new ArgumentException($"Tenant domain '{tenantDomain}' is not a host name (e.g. coelba.local).", nameof(tenantDomain));

        var client   = BuildClient(connectionString, tenantDomain);
        var provider = new RestAssetProvider(client, tenantDomain);
        try
        {
            await provider.InitializeAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (RestProviderFailure.IsTranslatable(ex, ct))
        {
            throw RestProviderFailure.OfConnect(client.BaseAddress, ex);
        }
        return provider;
    }

    private HttpClient BuildClient(string baseUrl, string? tenantDomain = null)
    {
        // Named (not the anonymous default) so a host can attach request handlers scoped
        // to GeoAssets.Server calls specifically — e.g. GeoAssets.Web attaches an MSAL
        // AuthorizationMessageHandler to this name (XD01-17) without also attaching a
        // bearer token to arbitrary REST URLs a user might type into the provider-pool UI.
        var client = _httpFactory.CreateClient("GeoAssetsServer");
        // This entry's client only (XD01-484): the factory hands out a new HttpClient per call.
        if (tenantDomain is not null)
            client.DefaultRequestHeaders.Add(TenantDomain.Header, tenantDomain);
        client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
        return client;
    }
}
