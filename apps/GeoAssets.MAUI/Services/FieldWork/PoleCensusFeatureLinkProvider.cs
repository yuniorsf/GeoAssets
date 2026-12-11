using GeoAssets.Core.Interfaces;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.FeatureActions;
using GeoAssets.Shared.Services.FieldWork;

namespace GeoAssets.MAUI.Services.FieldWork;

/// <summary>
/// XD01-642: "Pole census" in the map's context menu on a pole (<see cref="FieldWorkPoles.IsPole"/>), opening
/// <see cref="FieldWorkRoutes.PoleCensus"/> for it. The feature is the active entry's (<see cref="FeatureEditing.FindAsync"/>);
/// one it can't find or read offers nothing.
/// </summary>
internal sealed class PoleCensusFeatureLinkProvider(IAssetProvider assets) : IFeatureLinkProvider
{
    public const string LabelKey = "fieldWork.poleCensus";

    public async Task<IReadOnlyList<FeatureLink>> GetLinksAsync(string featureId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(featureId);

        var feature = await FeatureEditing.FindAsync(assets, featureId, ct).ConfigureAwait(false);
        return feature is not null && FieldWorkPoles.IsPole(assets, feature)
            ? [new FeatureLink(LabelKey, FieldWorkRoutes.PoleCensus(featureId), "📋")]
            : [];
    }
}
