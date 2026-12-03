using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;

namespace GeoAssets.Workflow.Targets;

/// <summary>
/// <see cref="ISourceAssetTypeReader"/> of a host that holds the kernel's catalog itself (XD01-566): the kernel's asset types
/// are its <see cref="IAssetProvider"/>'s. Such a host takes no silo orders (ADR-003 D2: the kernel-hosted module refuses
/// them, <c>422 orders.source-unsupported</c>), so it cannot answer for a silo.
/// </summary>
public sealed class AssetProviderSourceAssetTypeReader(IAssetProvider assets) : ISourceAssetTypeReader
{
    private readonly IAssetProvider _assets = assets ?? throw new ArgumentNullException(nameof(assets));

    public Task<IReadOnlyList<AssetType>> GetAssetTypesAsync(string? sourceTenantDomain, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (sourceTenantDomain is not null)
        {
            throw new SourceAssetTypesUnavailableException(
                $"This host holds only the kernel's catalog and cannot read the asset types of the silo '{sourceTenantDomain}'.");
        }

        return Task.FromResult(_assets.GetAssetTypes());
    }
}
