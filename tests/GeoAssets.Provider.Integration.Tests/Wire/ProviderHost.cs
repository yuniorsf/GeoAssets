using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Provider.Rest;
using GeoAssets.Provider.WFS;
using GeoAssets.Provider.WMS;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GeoAssets.Provider.Integration.Tests.Wire;

/// <summary>
/// The providers composed as a host composes them (XD01-529): <c>AddGeoAssetsRest</c>, <c>AddGeoAssetsWfs</c> and
/// <c>AddGeoAssetsWms</c>, with the named <c>GeoAssetsServer</c> client every REST and WFS request goes through given
/// <see cref="WireStubs.ClientTimeout"/>, and the providers' log kept in <see cref="Log"/>.
/// </summary>
internal sealed class ProviderHost : IDisposable
{
    private readonly ServiceProvider _services;

    public ProviderHost()
    {
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(Log).SetMinimumLevel(LogLevel.Debug));
        services.AddHttpClient(WfsProviderFactory.HttpClientName, client => client.Timeout = WireStubs.ClientTimeout);
        services.AddGeoAssetsRest();
        services.AddGeoAssetsWfs();
        services.AddGeoAssetsWms();
        _services = services.BuildServiceProvider();
    }

    public RecordingLoggerProvider Log { get; } = new();

    public IProviderPlugin Plugin(string id) =>
        _services.GetServices<IProviderPlugin>().Single(p => string.Equals(p.Id, id, StringComparison.Ordinal));

    public Task<IAssetProvider> ConnectAsync(string pluginId, params (string Key, string Value)[] values)
    {
        var config = new ProviderConfig();
        foreach (var (key, value) in values)
            config.Set(key, value);
        return Plugin(pluginId).CreateAsync(config, _services);
    }

    /// <summary>A REST entry on <paramref name="apiBase"/> (e.g. <c>http://127.0.0.1:1234/api/geoassets</c>), of the silo
    /// <paramref name="tenantDomain"/> when one is named.</summary>
    public async Task<RestAssetProvider> ConnectRestAsync(string apiBase, string? tenantDomain = null) =>
        (RestAssetProvider)await ConnectAsync("rest", ("url", apiBase), ("tenantDomain", tenantDomain ?? string.Empty));

    public void Dispose() => _services.Dispose();
}
