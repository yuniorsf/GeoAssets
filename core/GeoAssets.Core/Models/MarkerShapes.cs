namespace GeoAssets.Core.Models;

/// <summary>
/// How a point's <see cref="MarkerShape"/> resolves (XD01-509), as every renderer and the legend resolve it. A
/// <see cref="Layer"/> without a shape inherits its <see cref="AssetType"/>'s, and a blank <see cref="Layer.IconUrl"/> the
/// type's <see cref="AssetType.IconUrl"/>; an open Project's type override, then its rule override, lay their own over that
/// (<see cref="ProjectStyleOverride.MarkerShape"/>, <see cref="ProjectStyleOverride.IconUrl"/>). The result is
/// <see cref="Effective"/>: the shape when one is set (<see cref="MarkerShape.Icon"/> without an icon URL is a circle), else
/// <see cref="MarkerShape.Icon"/> when there is an icon URL (as an icon URL alone always drew), else a circle.
/// </summary>
public static class MarkerShapes
{
    /// <summary>Every shape, in the order a picker lists them.</summary>
    public static IReadOnlyList<MarkerShape> All { get; } =
        [MarkerShape.Circle, MarkerShape.Square, MarkerShape.Triangle, MarkerShape.Diamond, MarkerShape.Star, MarkerShape.Cross, MarkerShape.Icon];

    /// <summary>The shape's serialized name: <c>circle</c>, <c>square</c>, … — what the map scripts take.</summary>
    public static string Name(MarkerShape shape) => shape switch
    {
        MarkerShape.Square => "square",
        MarkerShape.Triangle => "triangle",
        MarkerShape.Diamond => "diamond",
        MarkerShape.Star => "star",
        MarkerShape.Cross => "cross",
        MarkerShape.Icon => "icon",
        MarkerShape.Custom => "custom",
        _ => "circle",
    };

    /// <summary>The shape named <paramref name="name"/> (<see cref="Name"/>, ignoring case and surrounding blanks) among
    /// <see cref="All"/> — <c>custom</c> (<see cref="MarkerShape.Custom"/>, a Project's shape, XD01-511) is none of them.</summary>
    public static bool TryParse(string? name, out MarkerShape shape)
    {
        var text = name?.Trim();
        foreach (var candidate in All)
        {
            if (string.Equals(Name(candidate), text, StringComparison.OrdinalIgnoreCase))
            {
                shape = candidate;
                return true;
            }
        }

        shape = MarkerShape.Circle;
        return false;
    }

    /// <summary>The shape drawn for a resolved <paramref name="shape"/> (<c>null</c> = none set) and icon URL.</summary>
    public static MarkerShape Effective(MarkerShape? shape, string? iconUrl)
    {
        var hasIcon = !string.IsNullOrWhiteSpace(iconUrl);
        return shape switch
        {
            MarkerShape.Icon => hasIcon ? MarkerShape.Icon : MarkerShape.Circle,
            { } set => set,
            null => hasIcon ? MarkerShape.Icon : MarkerShape.Circle,
        };
    }

    /// <summary>The shape set for features <paramref name="layer"/> (or no layer) styles: its own, else <paramref name="assetType"/>'s.
    /// A catalog <see cref="MarkerShape.Custom"/> reads as none set (XD01-511: only a Project names its own shapes).</summary>
    public static MarkerShape? Of(Layer? layer, AssetType assetType)
    {
        ArgumentNullException.ThrowIfNull(assetType);
        return Catalog(layer?.MarkerShape) ?? Catalog(assetType.MarkerShape);
    }

    /// <summary>A catalog member's shape: <paramref name="shape"/>, <c>null</c> for <see cref="MarkerShape.Custom"/> (XD01-511).</summary>
    public static MarkerShape? Catalog(MarkerShape? shape) => shape == MarkerShape.Custom ? null : shape;

    /// <summary>The icon URL for features <paramref name="layer"/> (or no layer) styles: its own, else <paramref name="assetType"/>'s; <c>null</c> when blank.</summary>
    public static string? IconOf(Layer? layer, AssetType assetType)
    {
        ArgumentNullException.ThrowIfNull(assetType);
        return NonBlank(layer?.IconUrl) ?? NonBlank(assetType.IconUrl);
    }

    /// <summary>
    /// Whether features <paramref name="layer"/> (or no layer) styles draw their icon tinted (XD01-510): the layer's
    /// <see cref="Layer.IconTint"/>, else <paramref name="assetType"/>'s; <c>null</c> when neither says (= untinted).
    /// </summary>
    public static bool? TintOf(Layer? layer, AssetType assetType)
    {
        ArgumentNullException.ThrowIfNull(assetType);
        return layer?.IconTint ?? assetType.IconTint;
    }

    private static string? NonBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
