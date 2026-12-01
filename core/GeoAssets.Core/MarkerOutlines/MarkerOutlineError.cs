namespace GeoAssets.Core.MarkerOutlines;

/// <summary>Why an outline was refused (XD01-511, <see cref="SvgPathOutline"/>) — the UI's message key is
/// <c>layerStyle.shapes.error.{name in camelCase}</c>.</summary>
public enum MarkerOutlineError
{
    /// <summary>No path data.</summary>
    Empty,

    /// <summary>The path data is longer than <see cref="MarkerOutlineLimits.MaxTextLength"/> characters (or a pasted SVG
    /// than <see cref="MarkerOutlineLimits.MaxSvgTextLength"/>).</summary>
    TooLong,

    /// <summary>Something that isn't SVG path data at <see cref="MarkerOutlineResult.Position"/>: an unknown command, a
    /// missing or malformed number or flag, or not starting with a move-to.</summary>
    Syntax,

    /// <summary>More than <see cref="MarkerOutlineLimits.MaxPoints"/> points once curves and arcs are flattened.</summary>
    TooManyPoints,

    /// <summary>More than <see cref="MarkerOutlineLimits.MaxRings"/> rings.</summary>
    TooManyRings,

    /// <summary>Nothing with an area is left: every ring has fewer than three distinct points or none, or no extent.</summary>
    Degenerate,

    /// <summary>A pasted SVG that isn't well-formed XML with an <c>&lt;svg&gt;</c> root.</summary>
    NotSvg,

    /// <summary>A pasted SVG without a <c>&lt;path d="…"&gt;</c>.</summary>
    NoPath,
}
