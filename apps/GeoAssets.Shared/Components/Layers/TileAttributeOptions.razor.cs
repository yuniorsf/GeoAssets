using GeoAssets.Shared.Services.LayerScope;
using GeoAssets.Shared.Services.LayerStyle;
using Microsoft.AspNetCore.Components;

namespace GeoAssets.Shared.Components.Layers;

/// <summary>
/// The suggestions of one of the style drawer's attribute pickers (XD01-506): a <c>&lt;datalist&gt;</c> of
/// <see cref="Keys"/> — on a MapLibre map each option labelled with whether the attribute is in the tiles (XD01-512,
/// <see cref="TileAttributeHint.TextKey"/> of <see cref="LayerStyleTileAttributes.Of"/>).
/// </summary>
public partial class TileAttributeOptions
{
    /// <summary>The datalist's id (an input's <c>list</c>).</summary>
    [Parameter, EditorRequired] public string Id { get; set; } = string.Empty;

    /// <summary>The attribute names suggested.</summary>
    [Parameter] public IReadOnlyList<string> Keys { get; set; } = [];

    /// <summary>The tiles' statuses; <c>null</c> = not a MapLibre tile source (options unlabelled).</summary>
    [Parameter] public LayerStyleTileAttributes? TileAttributes { get; set; }

    private string? LabelOf(string key) =>
        TileAttributes?.Of(key) is { } status ? L[TileAttributeHint.TextKey(status)] : null;
}
