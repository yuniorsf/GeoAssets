using System.Reflection;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;

namespace GeoAssets.Web.Tests.Map;

/// <summary>
/// <see cref="DispatchProxy"/> doubles: <see cref="Remote"/> makes an <see cref="ISelectionRemoteProvider"/> answering its
/// tenant and asset types (everything else default), <see cref="Inert{T}"/> any interface answering defaults (a project
/// session with no Project open).
/// </summary>
internal class SelectionProxy : DispatchProxy
{
    private string? _tenantDomain;
    private IReadOnlyList<AssetType> _assetTypes = [];

    public static ISelectionRemoteProvider Remote(string? tenantDomain, params AssetType[] assetTypes)
    {
        var proxy = Create<ISelectionRemoteProvider, SelectionProxy>();
        var self = (SelectionProxy)(object)proxy;
        self._tenantDomain = tenantDomain;
        self._assetTypes = assetTypes;
        return proxy;
    }

    public static T Inert<T>() where T : class => Create<T, SelectionProxy>();

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        return targetMethod.Name switch
        {
            "get_SiloTenantDomain" or "get_TenantDomain" => _tenantDomain,
            "get_BaseAddress" => new Uri("https://gw.test/api/geoassets/"),
            nameof(IAssetProvider.GetAssetTypes) => _assetTypes,
            _ when targetMethod.ReturnType == typeof(Task) => Task.CompletedTask,
            _ => targetMethod.ReturnType.IsValueType && targetMethod.ReturnType != typeof(void)
                ? Activator.CreateInstance(targetMethod.ReturnType)
                : null,
        };
    }
}
