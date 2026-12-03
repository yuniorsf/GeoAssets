using GeoAssets.Core.Interfaces;
using GeoAssets.Shared.Interfaces;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.LayerLegend;
using GeoAssets.Workflow.Rest;
using GeoAssets.Workflow.Targets;

namespace GeoAssets.Web.Services.Map;

/// <summary>
/// REST adapter for <see cref="IMapSelectionResolver"/> (XD01-310): normalises the gesture with
/// <see cref="MapSelectionRequest.FromGesture"/> and runs it through the server's
/// <c>POST selection/resolve</c> via <see cref="RestMapSelectionClient"/>. It lives in the host
/// because <c>GeoAssets.Shared</c> owns the port but does not reference the workflow REST client.
/// The client's exceptions pass through unchanged — they are already the domain's
/// (<c>SelectionTooLargeException</c>, <c>InvalidSelectionFenceException</c>, …).
/// <para>The gesture is resolved against every source the map shows (XD01-513, <see cref="MapSelectionSources"/>): the
/// kernel and each distributor silo, a silo's request carrying its tenant domain so the gateway routes it there — all at
/// once, under the gesture's token. The ids are merged (ordinal, de-duplicated, ordinal-sorted), each keeping its source
/// (XD01-522; an id two sources answer keeps the first in pool order, the kernel before the silos). It is all or nothing: the
/// first source to fail cancels the others and fails the gesture with its exception, and a merged result above
/// <paramref name="ceiling"/> throws <see cref="SelectionTooLargeException"/>, as one source's would. A map that shows no
/// source resolves to no id, without a request.</para>
/// </summary>
/// <param name="ceiling">The most ids one gesture may resolve to across its sources — the bound one source puts on its
/// own (<see cref="OrderTargetSelectionOptions.DefaultMaxResolved"/>).</param>
internal sealed class RestMapSelectionResolver(
    RestMapSelectionClient client,
    IProviderPool pool,
    LayerScopeWorkspace layerScopes,
    int ceiling = OrderTargetSelectionOptions.DefaultMaxResolved) : IMapSelectionResolver
{
    /// <remarks>An unusable area is rejected by <see cref="MapSelectionRequest.FromGesture"/>
    /// before any request is sent.</remarks>
    public async Task<IReadOnlyList<MapSelectionEntry>> ResolveAsync(MapSelectionGesture gesture, CancellationToken ct)
    {
        var request = MapSelectionRequest.FromGesture(gesture);
        var sources = MapSelectionSources.Plan(pool.All, layerScopes.Effective);
        if (sources.Count == 0) return [];

        using var failFast = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var results = await Task.WhenAll(sources.Select(source => ResolveSourceAsync(request, source, failFast))).ConfigureAwait(false);

        var merged = sources
            .Zip(results, (source, ids) => ids.Select(id => new MapSelectionEntry(id, source.TenantDomain)))
            .SelectMany(entries => entries)
            .DistinctBy(entry => entry.FeatureId, StringComparer.Ordinal)
            .OrderBy(entry => entry.FeatureId, StringComparer.Ordinal)
            .ToList();
        if (merged.Count > ceiling) throw new SelectionTooLargeException(merged.Count, ceiling);
        return merged;
    }

    /// <summary>One source's ids; a failure cancels the gesture's other sources before it propagates.</summary>
    private async Task<IReadOnlyList<string>> ResolveSourceAsync(
        MapSelectionRequest request, MapSelectionSource source, CancellationTokenSource failFast)
    {
        try
        {
            var filtered = request.ForAssetTypes(source.AssetTypeIds);
            return await client.ResolveAsync(filtered.StrategyId, filtered.Parameters, source.TenantDomain, failFast.Token).ConfigureAwait(false);
        }
        catch
        {
            await failFast.CancelAsync().ConfigureAwait(false);
            throw;
        }
    }
}
