using GeoAssets.Core.Models;
using GeoAssets.Workflow.Targets;

namespace GeoAssets.Workflow.Rest;

/// <summary>
/// An <see cref="ISourceAssetTypeReader"/> that answers from <see cref="SourceAssetTypeCache"/> while a source's asset types are
/// fresh, and reads them through <paramref name="inner"/> otherwise (XD01-566). A failed or cancelled read caches nothing.
/// </summary>
public sealed class CachingSourceAssetTypeReader(ISourceAssetTypeReader inner, SourceAssetTypeCache cache) : ISourceAssetTypeReader
{
    private readonly ISourceAssetTypeReader _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly SourceAssetTypeCache _cache = cache ?? throw new ArgumentNullException(nameof(cache));

    public async Task<IReadOnlyList<AssetType>> GetAssetTypesAsync(string? sourceTenantDomain, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_cache.TryGet(sourceTenantDomain, out var cached)) return cached;

        var read = await _inner.GetAssetTypesAsync(sourceTenantDomain, ct).ConfigureAwait(false);
        _cache.Set(sourceTenantDomain, read);
        return read;
    }
}
