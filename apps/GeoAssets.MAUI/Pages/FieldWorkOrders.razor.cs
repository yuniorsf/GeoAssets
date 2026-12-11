using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.MAUI.Services.FieldWork;
using GeoAssets.Shared.Services.Offline;
using GeoAssets.Workflow.Orders;
using Microsoft.AspNetCore.Components;

namespace GeoAssets.MAUI.Pages;

public sealed partial class FieldWorkOrders
{
    [Inject] private ILocalServiceOrderStore LocalServiceOrderStore { get; set; } = default!;
    [Inject] private IAssetProvider AssetProvider { get; set; } = default!;

    private IReadOnlyList<ServiceOrder>? _orders;

    protected override async Task OnInitializedAsync() => _orders = await LocalServiceOrderStore.GetAllAsync();

    private bool IsPole(GeoFeature feature) => FieldWorkPoles.IsPole(AssetProvider, feature);
}
