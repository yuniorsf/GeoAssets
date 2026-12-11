namespace GeoAssets.Shared.Services.FeatureActions;

/// <summary>
/// XD01-642: what a host adds to the map's context menu for a feature, beyond the kernel's feature actions
/// (<see cref="IFeatureActionsClient"/>) — e.g. MAUI's pole census on a pole. None is registered by default, so a host that
/// adds none (the Web) keeps the menu as it was. A provider answers no links rather than throwing when it can't tell.
/// </summary>
public interface IFeatureLinkProvider
{
    /// <summary>The links for <paramref name="featureId"/>, possibly none.</summary>
    Task<IReadOnlyList<FeatureLink>> GetLinksAsync(string featureId, CancellationToken ct);
}
