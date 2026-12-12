using GeoAssets.Core.Models;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Shared.Services.FieldWork;
using GeoAssets.Workflow.Orders;
using Microsoft.AspNetCore.Components;

namespace GeoAssets.Shared.Components.FieldWork;

/// <summary>
/// XD01-642: the field-work orders synced to the device, each opening its execution page, with a census link for each of
/// its target poles. Presentational: the host (MAUI's <c>/field-work</c> page) hands it the orders from its local store and
/// says which target features are poles. Orders still to be worked come first, in title order; inspected, in review or
/// cancelled ones are only counted. XD01-653: the FTTH drop-install orders are listed too, each opening its checklist
/// (<see cref="FieldWorkRoutes.Open"/>) — an activated one is only counted.
/// </summary>
public partial class FieldWorkOrderList
{
    /// <summary>The orders on the device; those neither of a field-work type nor FTTH drop-install are left out.</summary>
    [Parameter] public IReadOnlyList<ServiceOrder> Orders { get; set; } = [];

    /// <summary>Whether a target feature is a pole, so its census is offered; none is without it.</summary>
    [Parameter] public Func<GeoFeature, bool>? IsPole { get; set; }

    private List<ServiceOrder> _active = [];
    private int _finishedCount;

    protected override void OnParametersSet()
    {
        var fieldWork = Orders
            .Where(o => FieldWorkRoutes.IsFieldWorkOrderType(o.OrderTypeId) || FieldWorkRoutes.IsFtthDropInstallOrderType(o.OrderTypeId))
            .ToList();
        _active = [.. fieldWork.Where(o => !IsFinished(o.Status)).OrderBy(o => o.Title, StringComparer.CurrentCulture).ThenBy(o => o.Id, StringComparer.Ordinal)];
        _finishedCount = fieldWork.Count - _active.Count;
    }

    private IEnumerable<string> PolesOf(ServiceOrder order) =>
        IsPole is null
            ? []
            : order.Features.Where(f => !string.IsNullOrEmpty(f.Id) && IsPole(f)).Select(f => f.Id).Distinct(StringComparer.Ordinal);

    private static bool IsFinished(string status) =>
        status is FieldWorkStatus.Inspected or FieldWorkStatus.ConflictReview or FieldWorkStatus.Cancelled or FtthDropInstallStatus.Activated;
}
