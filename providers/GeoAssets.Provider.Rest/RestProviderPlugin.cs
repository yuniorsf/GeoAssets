using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Providers;

namespace GeoAssets.Provider.Rest;

/// <summary>
/// Plugin that connects to a remote GeoAssets REST API. Its optional <c>tenantDomain</c> (XD01-484) is the distributor
/// silo the gateway routes the entry's requests to — sent as their <see cref="TenantDomain.Header"/> (e.g.
/// <c>coelba.local</c>); a host name, or blank for the kernel itself. Such an entry is a read-only view of the silo drawn
/// from its tiles (see <see cref="RestAssetProvider.TenantDomain"/>).
/// </summary>
public sealed class RestProviderPlugin(RestProviderFactory factory) : IProviderPlugin
{
    public string Id => "rest";
    public string DisplayName => "REST API";
    public string Description => "Connect to a remote GeoAssets server via HTTP";

    public IReadOnlyList<ProviderConfigField> ConfigFields =>
    [
        new("name",
            Label: "Collection name",
            Placeholder: "Remote collection"),
        new("url",
            Label: "API base URL",
            Type: ProviderFieldType.Url,
            Placeholder: "https://api.example.com/api/geoassets",
            Required: true),
        new("tenantDomain",
            Label: "Tenant domain (silo, optional)",
            Placeholder: "coelba.local")
    ];

    public Task<IAssetProvider> CreateAsync(
        ProviderConfig config,
        IServiceProvider services,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        var url = config.Get("url").Trim();
        if (string.IsNullOrEmpty(url))
            throw new InvalidOperationException("API base URL is required.");

        var tenantDomain = config.Get("tenantDomain").Trim();
        if (tenantDomain.Length > 0 && !TenantDomain.IsValid(tenantDomain))
            throw new InvalidOperationException($"Tenant domain '{tenantDomain}' is not a host name (e.g. coelba.local).");

        return factory.CreateAsync(url, tenantDomain.Length > 0 ? tenantDomain : null, ct);
    }
}
