using GeoAssets.Core.Interfaces;

namespace GeoAssets.Web.Tests.Map;

/// <summary>A REST entry's provider for the resolver's tests (XD01-513): a remote provider of the kernel or a silo.</summary>
internal interface ISelectionRemoteProvider : IAssetProvider, IRemoteAssetProvider
{
    string? SiloTenantDomain { get; }

    string? IRemoteAssetProvider.TenantDomain => SiloTenantDomain;
}
