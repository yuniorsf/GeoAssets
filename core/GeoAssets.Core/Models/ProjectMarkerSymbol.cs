namespace GeoAssets.Core.Models;

/// <summary>
/// A marker shape of a Project's own library (Project schema v3, XD01-511, <see cref="ProjectLayerScope.MarkerSymbols"/>):
/// a vector outline drawn like a built-in <see cref="MarkerShape"/> — in the style's colors, halo, size, rotation and
/// state — wherever a <see cref="ProjectStyleOverride"/> names it (<see cref="MarkerShape.Custom"/> +
/// <see cref="ProjectStyleOverride.MarkerSymbolId"/>), on the kernel's and every silo's tiles alike. Only coordinates are
/// stored: <see cref="Outline"/> is what <see cref="MarkerOutlines.SvgPathOutline.Parse"/> made of the path data typed or
/// pasted.
/// </summary>
public sealed class ProjectMarkerSymbol
{
    /// <summary>How many shapes one Project's library holds at most.</summary>
    public const int MaxPerProject = 200;

    /// <summary>How long a <see cref="Name"/> may be.</summary>
    public const int MaxNameLength = 80;

    /// <summary>The shape's id — what <see cref="ProjectStyleOverride.MarkerSymbolId"/> names.</summary>
    public Guid Id { get; set; }

    /// <summary>The name the pickers and the Shapes list show.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// The normalized outline (<see cref="MarkerOutlines.SvgPathOutline"/>): absolute <c>M x y L x y … Z</c> rings only, one
    /// <c>M</c> per ring, every ring closed, in the unit box centred on (0, 0) (the larger side spans −1 to 1), y down,
    /// invariant numbers of at most 4 decimals — inside under the even-odd rule. It is SVG path data as well.
    /// </summary>
    public string Outline { get; set; } = string.Empty;

    /// <summary>A hash of <see cref="Outline"/> (<see cref="MarkerOutlines.SvgPathOutline.VersionOf"/>): 16 lower-case hex digits.
    /// A new outline is a new version — the map's image id is <c>geoassets-marker-custom-{Version}</c>.</summary>
    public string Version { get; set; } = string.Empty;

    /// <summary>Which point of the shape sits on the feature; <c>null</c> = <see cref="MarkerSymbolAnchor.Center"/>.</summary>
    public MarkerSymbolAnchor? Anchor { get; set; }
}
