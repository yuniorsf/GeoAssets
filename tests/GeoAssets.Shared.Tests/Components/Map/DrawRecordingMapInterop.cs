using System.Text.Json;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Rendering;
using GeoAssets.Shared.Interfaces;
using Microsoft.JSInterop;

namespace GeoAssets.Shared.Tests.Components.Map;

/// <summary>
/// XD01-687: an <see cref="IMapInterop"/> recording the drawing calls the map tool bar and the map workspace make
/// (<see cref="Calls"/>, in order: <c>enable:Point</c>, <c>disable</c>, <c>snap:id1,id2</c>, <c>snap-clear</c>,
/// <c>invalidate</c>, <c>pan:id</c>); every other member does nothing. XD01-688: <see cref="Panning"/>, when set, runs as a pan
/// is asked for, so a test can look at what had rendered by then.
/// </summary>
internal sealed class DrawRecordingMapInterop : IMapInterop
{
    private readonly List<string> _calls = [];

    public IReadOnlyList<string> Calls => _calls;

    public IEnumerable<string> DrawCalls => _calls.Where(c => c.StartsWith("enable:", StringComparison.Ordinal) || string.Equals(c, "disable", StringComparison.Ordinal));

    public IEnumerable<string> PanCalls => _calls.Where(c => c.StartsWith("pan:", StringComparison.Ordinal));

    /// <summary>Runs with the feature id each time <see cref="PanToFeatureAsync"/> is called, before the call is recorded.</summary>
    public Action<string>? Panning { get; set; }

    public void Reset() => _calls.Clear();

    public Task EnableDrawModeAsync(string divId, GeometryType mode)
    {
        _calls.Add("enable:" + mode);
        return Task.CompletedTask;
    }

    public Task DisableDrawModeAsync(string divId)
    {
        _calls.Add("disable");
        return Task.CompletedTask;
    }

    public Task SetSnapTargetLayerAsync(string divId, IReadOnlyCollection<string> allowedTargetAssetTypeIds)
    {
        _calls.Add("snap:" + string.Join(",", allowedTargetAssetTypeIds));
        return Task.CompletedTask;
    }

    public Task ClearSnapTargetScopeAsync(string divId)
    {
        _calls.Add("snap-clear");
        return Task.CompletedTask;
    }

    public Task InvalidateSizeAsync(string divId)
    {
        _calls.Add("invalidate");
        return Task.CompletedTask;
    }

    public Task PanToFeatureAsync(string divId, string featureId)
    {
        Panning?.Invoke(featureId);
        _calls.Add("pan:" + featureId);
        return Task.CompletedTask;
    }

    public Task InitializeMapAsync(string divId, double lat, double lon, int zoom) => Task.CompletedTask;
    public Task DestroyMapAsync(string divId) => Task.CompletedTask;
    public Task SetViewAsync(string divId, double lat, double lon, int zoom) => Task.CompletedTask;
    public Task RenderFeatureAsync(string divId, GeoFeature feature) => Task.CompletedTask;
    public Task RenderAllFeaturesAsync(string divId, IEnumerable<GeoFeature> features) => Task.CompletedTask;
    public Task RenderAllFeaturesAsync(string divId, IReadOnlyList<JsonElement> features) => Task.CompletedTask;
    public Task RenderAllFeaturesRawJsonAsync(string divId, string rawFeaturesJson) => Task.CompletedTask;
    public Task RenderFeatureBatchRawJsonAsync(string divId, string rawFeaturesJson) => Task.CompletedTask;
    public Task RenderFeatureBatchAsync(string divId, IEnumerable<GeoFeature> features) => Task.CompletedTask;
    public Task RenderFeatureBatchAsync(string divId, IReadOnlyList<JsonElement> features) => Task.CompletedTask;
    public Task RemoveFeatureAsync(string divId, string featureId) => Task.CompletedTask;
    public Task ClearAllFeaturesAsync(string divId) => Task.CompletedTask;
    public Task<int> BeginViewportRenderAsync(string divId) => Task.FromResult(0);
    public Task EndViewportRenderAsync(string divId, int generation) => Task.CompletedTask;
    public Task AddTileLayerAsync(string divId, string layerId, string url, TileLayerOptions? options = null) => Task.CompletedTask;
    public Task RemoveTileLayerAsync(string divId, string layerId) => Task.CompletedTask;
    public Task AddWmsLayerAsync(string divId, string layerId, string wmsBaseUrl, WmsLayerOptions options) => Task.CompletedTask;
    public Task RemoveWmsLayerAsync(string divId, string layerId) => Task.CompletedTask;
    public Task SetLayerVisibilityAsync(string divId, string assetTypeId, bool visible) => Task.CompletedTask;
    public Task SetLayerZoomRangeAsync(string divId, string assetTypeId, int? minZoom, int? maxZoom) => Task.CompletedTask;
    public Task SetReferenceLayerAsync(string divId, string layerId, string rawFeaturesJson, ReferenceLayerOptions options) => Task.CompletedTask;
    public Task ClearReferenceLayerAsync(string divId, string layerId) => Task.CompletedTask;
    public Task<BoundingBox?> GetViewBoundsAsync(string divId) => Task.FromResult<BoundingBox?>(null);
    public Task FitBoundsAsync(string divId, double[] bbox) => Task.CompletedTask;
    public Task HighlightFeatureAsync(string divId, string featureId) => Task.CompletedTask;
    public Task ClearHighlightAsync(string divId, string featureId) => Task.CompletedTask;
    public Task RegisterEventHandlersAsync(string divId, DotNetObjectReference<object> handlerRef) => Task.CompletedTask;
}
