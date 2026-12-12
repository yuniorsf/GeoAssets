using GeoAssets.Core.Navigation;

namespace GeoAssets.Shared.Navigation;

/// <summary>
/// XD01-650: "Field-work dispatch" — the dispatcher's field-work orders and their dispatch to a contractor's technician.
/// Gated on <c>serviceorders:assign</c>, so the Web shows it to dispatchers and MAUI (no authorization service) never does.
/// </summary>
public sealed class FieldWorkDispatchMenuItem : MenuPageItem
{
    public override string Id => "field-work-dispatch";
    public override string LabelKey => "fieldWorkDispatch.title";
    public override string? Icon => "🚚";
    public override int SortOrder => 45;
    public override string RouteHref => "field-work-dispatch";
    public override string? RequiredPermission => "serviceorders:assign";
}
