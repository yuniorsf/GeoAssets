namespace GeoAssets.Shared.Services.FeatureActions;

/// <summary>
/// XD01-642: a link the map's context menu offers on a feature, to a page of the host (<paramref name="Href"/>), shown as
/// <paramref name="LabelKey"/> with <paramref name="Icon"/>.
/// </summary>
public sealed record FeatureLink(string LabelKey, string Href, string Icon);
