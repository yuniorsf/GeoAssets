using System.Text.Json;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Rendering;
using GeoAssets.Shared.Interfaces;
using Microsoft.JSInterop;

namespace GeoAssets.Shared.Tests.Services.Rendering;

/// <summary>
/// <see cref="IMapInterop"/> double for the provider layer renderers (XD01-422): records the WMS
/// layer calls, the feature batch renders (all three overloads), the single-feature renders and removals (also in
/// <see cref="Calls"/>, in order, with what <see cref="FakeTileLayerInterop"/> appends there — XD01-436) and the
/// view fits; every other member throws, so a test that completes proves nothing else on the map
/// was touched. Thread-safe — the vector renderer's reads run on <see cref="Core.Services.FeatureRenderPipeline"/>'s
/// background producer, and its awaits may resume off the test's thread.
/// </summary>
internal sealed class LayerRecordingMapInterop : IMapInterop
{
    private readonly Lock _gate = new();
    private readonly TaskCompletionSource _fitted = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public List<(string DivId, string LayerId, string BaseUrl, WmsLayerOptions Options)> WmsAdds { get; } = [];
    public List<(string DivId, string LayerId)> WmsRemoves { get; } = [];
    public List<(string DivId, IReadOnlyList<GeoFeature> Features)> FeatureBatches { get; } = [];
    public List<(string DivId, IReadOnlyList<JsonElement> Features)> JsonBatches { get; } = [];
    public List<(string DivId, string Json)> RawJsonBatches { get; } = [];
    public List<(string DivId, string FeatureId)> RemovedFeatures { get; } = [];
    public List<(string DivId, double[] Bbox)> FitCalls { get; } = [];
    public List<(string DivId, GeoFeature Feature)> RenderedFeatures { get; } = [];

    /// <summary>The single-feature renders (<c>render:{id}</c>) and removals (<c>remove:{id}</c>) in order, interleaved
    /// with the tile calls a <see cref="FakeTileLayerInterop"/> sharing this log appends.</summary>
    public List<string> Calls { get; } = [];

    /// <summary>Every viewport pass call, in order: <c>("begin", divId, generation)</c> / <c>("end", divId, generation)</c>.</summary>
    public List<(string Call, string DivId, int Generation)> ViewportPasses { get; } = [];
    private int _generation;

    /// <summary>Runs inside every raw-JSON chunk render, before it is recorded (e.g. a newer pan cancelling this one).</summary>
    public Func<Task>? WhileRenderingRawJson { get; init; }

    /// <summary>Runs inside every single-feature render, before it is recorded — a render still on its way to the map
    /// (XD01-574).</summary>
    public Func<GeoFeature, Task>? WhileRenderingFeature { get; set; }

    private readonly List<(int Count, TaskCompletionSource Reached)> _callWaiters = [];

    /// <summary>When set, every feature batch render fails with it.</summary>
    public Exception? FailBatchWith { get; init; }

    /// <summary>Completes on the first <see cref="FitBoundsAsync"/> call.</summary>
    public Task Fitted => _fitted.Task;

    /// <summary>Every feature id rendered through <see cref="RenderFeatureBatchAsync(string, IEnumerable{GeoFeature})"/>.</summary>
    public IReadOnlyList<string> RenderedFeatureIds
    {
        get { lock (_gate) return [.. FeatureBatches.SelectMany(b => b.Features).Select(f => f.Id)]; }
    }

    public Task AddWmsLayerAsync(string divId, string layerId, string wmsBaseUrl, WmsLayerOptions options)
    {
        lock (_gate) WmsAdds.Add((divId, layerId, wmsBaseUrl, options));
        return Task.CompletedTask;
    }

    public Task RemoveWmsLayerAsync(string divId, string layerId)
    {
        lock (_gate) WmsRemoves.Add((divId, layerId));
        return Task.CompletedTask;
    }

    public Task RenderFeatureBatchAsync(string divId, IEnumerable<GeoFeature> features)
    {
        if (FailBatchWith is { } failure) return Task.FromException(failure);
        lock (_gate) FeatureBatches.Add((divId, [.. features]));
        return Task.CompletedTask;
    }

    public Task RenderFeatureBatchAsync(string divId, IReadOnlyList<JsonElement> features)
    {
        lock (_gate) JsonBatches.Add((divId, features));
        return Task.CompletedTask;
    }

    public async Task RenderFeatureBatchRawJsonAsync(string divId, string rawFeaturesJson)
    {
        if (WhileRenderingRawJson is { } rendering) await rendering();
        lock (_gate) RawJsonBatches.Add((divId, rawFeaturesJson));
    }

    public Task<int> BeginViewportRenderAsync(string divId)
    {
        lock (_gate)
        {
            _generation++;
            ViewportPasses.Add(("begin", divId, _generation));
            return Task.FromResult(_generation);
        }
    }

    public Task EndViewportRenderAsync(string divId, int generation)
    {
        lock (_gate) ViewportPasses.Add(("end", divId, generation));
        return Task.CompletedTask;
    }

    public Task RemoveFeatureAsync(string divId, string featureId)
    {
        lock (_gate)
        {
            RemovedFeatures.Add((divId, featureId));
            AddCall("remove:" + featureId);
        }
        return Task.CompletedTask;
    }

    public async Task RenderFeatureAsync(string divId, GeoFeature feature)
    {
        if (WhileRenderingFeature is { } rendering) await rendering(feature);
        lock (_gate)
        {
            RenderedFeatures.Add((divId, feature));
            AddCall("render:" + feature.Id);
        }
    }

    /// <summary>Appends <paramref name="call"/> to <see cref="Calls"/>.</summary>
    public void Record(string call)
    {
        lock (_gate) AddCall(call);
    }

    /// <summary>Completes once <see cref="Calls"/> holds <paramref name="count"/> calls (XD01-574: syncs that resume on
    /// their own once the one before them is done).</summary>
    public Task CallsReached(int count)
    {
        lock (_gate)
        {
            if (Calls.Count >= count) return Task.CompletedTask;
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _callWaiters.Add((count, reached));
            return reached.Task;
        }
    }

    /// <summary>A snapshot of <see cref="Calls"/>.</summary>
    public IReadOnlyList<string> CallsSnapshot()
    {
        lock (_gate) return [.. Calls];
    }

    private void AddCall(string call)
    {
        Calls.Add(call);
        foreach (var waiter in _callWaiters.Where(w => Calls.Count >= w.Count).ToList())
        {
            _callWaiters.Remove(waiter);
            waiter.Reached.TrySetResult();
        }
    }

    public Task FitBoundsAsync(string divId, double[] bbox)
    {
        lock (_gate) FitCalls.Add((divId, bbox));
        _fitted.TrySetResult();
        return Task.CompletedTask;
    }

    public Task InitializeMapAsync(string divId, double lat, double lon, int zoom) => throw new NotSupportedException();
    public Task DestroyMapAsync(string divId) => throw new NotSupportedException();
    public Task InvalidateSizeAsync(string divId) => throw new NotSupportedException();
    public Task SetViewAsync(string divId, double lat, double lon, int zoom) => throw new NotSupportedException();
    public Task RenderAllFeaturesAsync(string divId, IEnumerable<GeoFeature> features) => throw new NotSupportedException();
    public Task RenderAllFeaturesAsync(string divId, IReadOnlyList<JsonElement> features) => throw new NotSupportedException();
    public Task RenderAllFeaturesRawJsonAsync(string divId, string rawFeaturesJson) => throw new NotSupportedException();
    public Task ClearAllFeaturesAsync(string divId) => throw new NotSupportedException();
    public Task EnableDrawModeAsync(string divId, GeometryType mode) => throw new NotSupportedException();
    public Task DisableDrawModeAsync(string divId) => throw new NotSupportedException();
    public Task SetSnapTargetLayerAsync(string divId, IReadOnlyCollection<string> allowedTargetAssetTypeIds) => throw new NotSupportedException();
    public Task ClearSnapTargetScopeAsync(string divId) => throw new NotSupportedException();
    public Task AddTileLayerAsync(string divId, string layerId, string url, TileLayerOptions? options = null) => throw new NotSupportedException();
    public Task RemoveTileLayerAsync(string divId, string layerId) => throw new NotSupportedException();
    public Task SetLayerVisibilityAsync(string divId, string assetTypeId, bool visible) => throw new NotSupportedException();
    public Task SetLayerZoomRangeAsync(string divId, string assetTypeId, int? minZoom, int? maxZoom) => throw new NotSupportedException();
    public Task SetReferenceLayerAsync(string divId, string layerId, string rawFeaturesJson, ReferenceLayerOptions options) => throw new NotSupportedException();
    public Task ClearReferenceLayerAsync(string divId, string layerId) => throw new NotSupportedException();
    public Task<BoundingBox?> GetViewBoundsAsync(string divId) => throw new NotSupportedException();
    public Task PanToFeatureAsync(string divId, string featureId) => throw new NotSupportedException();
    public Task HighlightFeatureAsync(string divId, string featureId) => throw new NotSupportedException();
    public Task ClearHighlightAsync(string divId, string featureId) => throw new NotSupportedException();
    public Task RegisterEventHandlersAsync(string divId, DotNetObjectReference<object> handlerRef) => throw new NotSupportedException();
}
