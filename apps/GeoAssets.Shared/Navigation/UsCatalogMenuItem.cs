using GeoAssets.Core.Navigation;

namespace GeoAssets.Shared.Navigation;

/// <summary>
/// XD01-645: "US catalog" — the organization's versioned US items an inspection posts against. Gated on
/// <c>serviceorders:approve</c>, the inspecting supervisor's permission, so MAUI (no authorization service) never shows it.
/// </summary>
public sealed class UsCatalogMenuItem : MenuPageItem
{
    public override string Id => "us-catalog";
    public override string LabelKey => "usCatalog.title";
    public override string? Icon => "📒";
    public override int SortOrder => 46;
    public override string RouteHref => "us-catalog";
    public override string? RequiredPermission => "serviceorders:approve";
}
