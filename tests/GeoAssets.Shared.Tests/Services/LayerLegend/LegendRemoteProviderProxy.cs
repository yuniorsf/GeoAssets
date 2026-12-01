using System.Reflection;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Tests.Services.LayerLegend;

/// <summary>
/// A <see cref="DispatchProxy"/> making an <see cref="ILegendRemoteProvider"/> (XD01-504): every <see cref="IAssetProvider"/>
/// member is forwarded to a real <see cref="TestAssetProvider"/>, the remote members answer the base address and tenant given.
/// </summary>
internal class LegendRemoteProviderProxy : DispatchProxy
{
    private IAssetProvider _inner = null!;
    private string? _tenantDomain;
    private IReadOnlyList<AssetType>? _assetTypes;

    /// <summary>
    /// A remote provider over <paramref name="inner"/> serving <paramref name="tenantDomain"/>; with
    /// <paramref name="assetTypes"/> it answers those instead of the inner provider's (which always holds the built-in ones).
    /// </summary>
    public static ILegendRemoteProvider Create(TestAssetProvider inner, string? tenantDomain, IReadOnlyList<AssetType>? assetTypes = null)
    {
        var proxy = Create<ILegendRemoteProvider, LegendRemoteProviderProxy>();
        var self = (LegendRemoteProviderProxy)(object)proxy;
        self._inner = inner;
        self._tenantDomain = tenantDomain;
        self._assetTypes = assetTypes;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        switch (targetMethod.Name)
        {
            case "get_SiloTenantDomain":
            case "get_TenantDomain":
                return _tenantDomain;
            case "get_BaseAddress":
                return new Uri("https://gw.example/api/geoassets/");
            case nameof(IAssetProvider.GetAssetTypes) when _assetTypes is not null:
                return _assetTypes;
        }

        try
        {
            return targetMethod.Invoke(_inner, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }
}
