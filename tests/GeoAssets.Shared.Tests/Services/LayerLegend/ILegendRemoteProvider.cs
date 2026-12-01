using GeoAssets.Core.Interfaces;

namespace GeoAssets.Shared.Tests.Services.LayerLegend;

/// <summary>
/// A REST-like provider for the legend's tests (XD01-504): an <see cref="IAssetProvider"/> that is also an
/// <see cref="IRemoteAssetProvider"/>, made by <see cref="LegendRemoteProviderProxy"/>. Its tenant is a member of its own
/// (<see cref="SiloTenantDomain"/>) that the interface's default <see cref="IRemoteAssetProvider.TenantDomain"/> reads.
/// </summary>
internal interface ILegendRemoteProvider : IAssetProvider, IRemoteAssetProvider
{
    /// <summary>The silo's host name; <c>null</c> = the shared kernel.</summary>
    string? SiloTenantDomain { get; }

    string? IRemoteAssetProvider.TenantDomain => SiloTenantDomain;
}
