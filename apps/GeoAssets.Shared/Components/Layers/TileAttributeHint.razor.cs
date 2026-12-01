using System.Globalization;
using GeoAssets.Core.Rendering;
using GeoAssets.Shared.Services.LayerScope;
using GeoAssets.Shared.Services.LayerStyle;
using Microsoft.AspNetCore.Components;

namespace GeoAssets.Shared.Components.Layers;

/// <summary>
/// Under one of the style drawer's attribute pickers on a MapLibre map (XD01-512): whether the attribute entered is in the
/// edited tenant's vector tiles — "in the tiles" (a layer rule reads it), "will be added to the tiles" (<c>?props=</c>) or
/// "over the limit, overlay only" — a badge (<c>.tile-attribute-badge.is-in|is-added|is-over</c>) and a sentence, in
/// <see cref="Id"/> (the input's <c>aria-describedby</c>, announced politely). Nothing without a key or outside MapLibre.
/// </summary>
public partial class TileAttributeHint
{
    /// <summary>The hint's id.</summary>
    [Parameter, EditorRequired] public string Id { get; set; } = string.Empty;

    /// <summary>The attribute entered.</summary>
    [Parameter] public string? Key { get; set; }

    /// <summary>The tiles' statuses; <c>null</c> = not a MapLibre tile source (no hint).</summary>
    [Parameter] public LayerStyleTileAttributes? TileAttributes { get; set; }

    private TileAttributeAvailability? Status => TileAttributes?.Of(Key);

    private bool InvalidKey => !TileRequestedProperties.IsValidKey(Key?.Trim());

    /// <summary>
    /// The <c>aria-describedby</c> of the input the hint with <paramref name="id"/> describes: <paramref name="id"/> only when
    /// that hint renders (MapLibre mode and a key), joined after <paramref name="others"/>; <c>null</c> (no attribute) when
    /// nothing is left.
    /// </summary>
    public static string? DescribedBy(LayerStyleTileAttributes? tileAttributes, string? key, string id, string? others = null)
    {
        var hint = tileAttributes?.Of(key) is null ? null : id;
        return (others, hint) switch
        {
            (null, null) => null,
            (null, _) => hint,
            (_, null) => others,
            _ => others + " " + hint,
        };
    }

    /// <summary>The i18n key of <paramref name="status"/>'s short text (the badge, a datalist option's label).</summary>
    public static string TextKey(TileAttributeAvailability status) => status switch
    {
        TileAttributeAvailability.InTiles => "layerStyle.tiles.inTiles",
        TileAttributeAvailability.AddedToTiles => "layerStyle.tiles.added",
        _ => "layerStyle.tiles.overLimit",
    };

    private static string BadgeClass(TileAttributeAvailability status) => status switch
    {
        TileAttributeAvailability.InTiles => "is-in",
        TileAttributeAvailability.AddedToTiles => "is-added",
        _ => "is-over",
    };

    private string HelpOf(TileAttributeAvailability status) => InvalidKey ? L["layerStyle.tiles.invalidHelp"] : status switch
    {
        TileAttributeAvailability.InTiles => L["layerStyle.tiles.inTilesHelp"],
        TileAttributeAvailability.AddedToTiles => L["layerStyle.tiles.addedHelp"],
        _ => L.GetString("layerStyle.tiles.overLimitHelp", LayerStyleTileAttributes.MaxRequested.ToString(CultureInfo.CurrentCulture)),
    };
}
