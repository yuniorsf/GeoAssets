using GeoAssets.Core.Navigation;
using GeoAssets.Shared.Services.FieldWork;

namespace GeoAssets.MAUI.Navigation;

/// <summary>
/// XD01-642: "Field work" in the left nav — the list of the field-work orders synced to the device
/// (<see cref="FieldWorkRoutes.Orders"/>), from which a technician opens an order, a pole's census and the checklist.
/// MAUI only: the field-work pages live in this app.
/// </summary>
internal sealed class FieldWorkMenuItem : MenuPageItem
{
    public override string Id => "field-work";
    public override string LabelKey => "fieldWork.title";
    public override string? Icon => "🛠️";
    public override int SortOrder => 50;
    public override string RouteHref => FieldWorkRoutes.Orders;
}
