using GeoAssets.Shared.Interfaces;

namespace GeoAssets.Shared.Tests.Components.Map;

/// <summary>An <see cref="IMapSelectionInterop"/> recording the selection tools the map is asked to arm; every other call is a no-op.</summary>
internal sealed class ToolRecordingSelectionInterop : IMapSelectionInterop
{
    public List<MapSelectionTool> Tools { get; } = [];

    public Task SetSelectionToolAsync(string divId, MapSelectionTool tool)
    {
        Tools.Add(tool);
        return Task.CompletedTask;
    }

    public Task SetFeatureStatesAsync(string divId, IReadOnlyCollection<string> featureIds, MapFeatureState state) => Task.CompletedTask;
    public Task ClearFeatureStatesAsync(string divId) => Task.CompletedTask;
    public Task ShowSelectionOutlineAsync(string divId, double[][][] rings) => Task.CompletedTask;
    public Task ClearSelectionOutlineAsync(string divId) => Task.CompletedTask;
}
