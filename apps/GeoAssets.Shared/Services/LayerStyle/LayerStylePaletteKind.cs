namespace GeoAssets.Shared.Services.LayerStyle;

/// <summary>How a <see cref="LayerStylePalette"/> hands out colors (XD01-506).</summary>
public enum LayerStylePaletteKind
{
    /// <summary>An ordered ramp, sampled evenly from its first to its last color (ordered classes: ranges).</summary>
    Sequential,

    /// <summary>Distinct colors handed out in turn (unordered classes: categories).</summary>
    Qualitative,

    /// <summary>The user's own colors: nothing is drawn from the palette.</summary>
    Custom,
}
