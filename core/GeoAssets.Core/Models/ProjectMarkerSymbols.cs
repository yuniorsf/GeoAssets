using GeoAssets.Core.MarkerOutlines;

namespace GeoAssets.Core.Models;

/// <summary>
/// A Project's marker shape library (XD01-511, <see cref="ProjectLayerScope.MarkerSymbols"/>): finding a shape a style names,
/// making one from an accepted outline, and counting where one is used.
/// </summary>
public static class ProjectMarkerSymbols
{
    /// <summary>The shape <paramref name="id"/> of <paramref name="symbols"/> with a drawable outline (<see cref="IsDrawable"/>);
    /// <c>null</c> when it is missing or isn't (it is then drawn as a circle).</summary>
    public static ProjectMarkerSymbol? Find(IEnumerable<ProjectMarkerSymbol>? symbols, Guid? id)
    {
        if (symbols is null || id is not { } wanted) return null;
        var symbol = symbols.FirstOrDefault(s => s.Id == wanted);
        return symbol is not null && IsDrawable(symbol.Outline) ? symbol : null;
    }

    /// <summary>Whether <paramref name="outline"/> is a normalized outline within <see cref="MarkerOutlineLimits"/> (rings and
    /// points) — what the renderers draw; anything else (a hand-edited payload) is a circle.</summary>
    public static bool IsDrawable(string? outline)
    {
        if (outline is null || outline.Length > MarkerOutlineLimits.MaxPoints * 32) return false;
        var rings = SvgPathOutline.Rings(outline);
        return rings.Count is > 0 and <= MarkerOutlineLimits.MaxRings && rings.Sum(r => r.Count) <= MarkerOutlineLimits.MaxPoints;
    }

    /// <summary>A shape named <paramref name="name"/> (trimmed, at most <see cref="ProjectMarkerSymbol.MaxNameLength"/>
    /// characters) of an accepted <paramref name="outline"/>, its version computed.</summary>
    /// <exception cref="ArgumentException"><paramref name="outline"/> was refused.</exception>
    public static ProjectMarkerSymbol Create(Guid id, string name, MarkerOutlineResult outline, MarkerSymbolAnchor? anchor = null)
    {
        ArgumentNullException.ThrowIfNull(outline);
        if (outline.Outline is not { } normalized) throw new ArgumentException(outline.Message, nameof(outline));
        var trimmed = (name ?? string.Empty).Trim();
        return new ProjectMarkerSymbol
        {
            Id = id,
            Name = trimmed.Length > ProjectMarkerSymbol.MaxNameLength ? trimmed[..ProjectMarkerSymbol.MaxNameLength] : trimmed,
            Outline = normalized,
            Version = SvgPathOutline.VersionOf(normalized),
            Anchor = anchor is MarkerSymbolAnchor.Center ? null : anchor,
        };
    }

    /// <summary>How many style overrides of <paramref name="scope"/> (asset types' and rules', every tenant) draw the shape
    /// <paramref name="id"/>.</summary>
    public static int UsesOf(ProjectLayerScope? scope, Guid id) =>
        scope is null
            ? 0
            : scope.Overrides.Count(o => Uses(o.Style, id)) + scope.RuleOverrides.Count(o => Uses(o.StyleOverride, id));

    /// <summary>Whether <paramref name="style"/> draws the Project shape <paramref name="id"/>.</summary>
    public static bool Uses(ProjectStyleOverride? style, Guid id) =>
        style is { MarkerShape: MarkerShape.Custom } && style.MarkerSymbolId == id;
}
