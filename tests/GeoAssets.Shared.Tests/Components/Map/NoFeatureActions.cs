using GeoAssets.Workflow.Registry;
using GeoAssets.Shared.Services.FeatureActions;

namespace GeoAssets.Shared.Tests.Components.Map;

/// <summary>An <see cref="IFeatureActionsClient"/> offering no action for any feature.</summary>
internal sealed class NoFeatureActions : IFeatureActionsClient
{
    public Task<IReadOnlyList<FeatureActionDescriptor>> GetActionsAsync(string featureId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<FeatureActionDescriptor>>([]);
}
