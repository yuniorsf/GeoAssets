using GeoAssets.Core.Models;
using GeoAssets.Shared.Interfaces;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.LayerStyle;
using Microsoft.AspNetCore.Components;

namespace GeoAssets.Shared.Components.Layers;

/// <summary>
/// The style drawer's Scale & labels tab (XD01-506): the asset type's zoom range — catalog data (<see cref="AssetType.MinZoom"/>/
/// <see cref="AssetType.MaxZoom"/>), shown read only: a Project has no zoom override and the catalog API has no asset-type
/// update — and the draft's <see cref="ProjectLabelConfig"/> (text attribute, font size, colors, halo, offset, rotation,
/// lowest zoom — "Use current zoom" takes the map's).
/// </summary>
public partial class LayerStyleScaleTab
{
    [Inject] private MapLayerDisplayService LayerDisplay { get; set; } = null!;
    [Inject] private ICurrentMapContext MapContext { get; set; } = null!;

    /// <summary>The asset type edited.</summary>
    [Parameter, EditorRequired] public LayerStyleSource Source { get; set; } = null!;

    /// <summary>The working copy.</summary>
    [Parameter, EditorRequired] public LayerStyleDraft Draft { get; set; } = null!;

    /// <summary>The attribute names the pickers suggest.</summary>
    [Parameter] public IReadOnlyList<string> AttributeKeys { get; set; } = [];

    /// <summary>On a MapLibre map, whether each attribute is in the tiles (XD01-512); <c>null</c> = no marks.</summary>
    [Parameter] public LayerStyleTileAttributes? TileAttributes { get; set; }

    /// <summary>Raised after every edit.</summary>
    [Parameter] public EventCallback OnChanged { get; set; }

    private ProjectLabelConfig Label => Draft.Label;

    private int? CurrentZoom => LayerDisplay.CurrentZoom(MapContext.MapDivId);

    private static int? ClampZoom(int? zoom) =>
        zoom is { } z ? Math.Clamp(z, AssetTypeZoomRange.LowestZoom, AssetTypeZoomRange.HighestZoom) : null;

    private Task UseCurrentZoom() => Edit(() => Label.MinZoom = ClampZoom(CurrentZoom));

    private Task Edit(Action edit)
    {
        edit();
        return OnChanged.InvokeAsync();
    }
}
