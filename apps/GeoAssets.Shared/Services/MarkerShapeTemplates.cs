using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Services;

/// <summary>
/// The outlines the shape editor offers to start a Project shape from (XD01-511, <c>MarkerShapeEditorDialog</c>): the
/// built-in shapes' (<see cref="MarkerShapeOutlines"/>) and a few utility network glyphs — SVG path data, labelled
/// <c>layerStyle.shapes.template.{Key}</c>. Each is parsed like typed text, so it shows what the editor accepts.
/// </summary>
public static class MarkerShapeTemplates
{
    /// <summary>Every template, in the order the editor lists them: (key, path data, suggested anchor).</summary>
    public static IReadOnlyList<(string Key, string PathData, MarkerSymbolAnchor? Anchor)> All { get; } =
    [
        .. new[] { MarkerShape.Square, MarkerShape.Triangle, MarkerShape.Diamond, MarkerShape.Star, MarkerShape.Cross }
            .Select(shape => (MarkerShapes.Name(shape), MarkerShapeOutlines.Path(shape)!, (MarkerSymbolAnchor?)null)),
        ("recloser", "M -1 -1 L 1 -1 L 1 1 L -1 1 Z M 0.55 0 A 0.55 0.55 0 1 0 -0.55 0 A 0.55 0.55 0 1 0 0.55 0 Z", null),
        ("switch", "M -1 -0.2 L -0.45 -0.2 L 0.5 -0.95 L 0.75 -0.65 L -0.2 0.2 L -1 0.2 Z M 0.4 -0.2 L 1 -0.2 L 1 0.2 L 0.4 0.2 Z", null),
        ("capacitor", "M -0.65 -1 L -0.2 -1 L -0.2 1 L -0.65 1 Z M 0.2 -1 L 0.65 -1 L 0.65 1 L 0.2 1 Z", null),
        ("regulator", "M 1 0 A 1 1 0 1 1 -1 0 A 1 1 0 1 1 1 0 Z M 0 -0.6 L 0.55 0.4 L -0.55 0.4 Z", null),
        ("transformer", "M -1 0 A 0.6 0.6 0 1 1 0.2 0 A 0.6 0.6 0 1 1 -1 0 Z M -0.2 0 A 0.6 0.6 0 1 1 1 0 A 0.6 0.6 0 1 1 -0.2 0 Z", null),
        ("pin", "M 0 1 C -0.35 0.45 -0.75 0.05 -0.75 -0.3 A 0.75 0.75 0 1 1 0.75 -0.3 C 0.75 0.05 0.35 0.45 0 1 Z M 0.3 -0.3 A 0.3 0.3 0 1 0 -0.3 -0.3 A 0.3 0.3 0 1 0 0.3 -0.3 Z", MarkerSymbolAnchor.Bottom),
    ];
}
