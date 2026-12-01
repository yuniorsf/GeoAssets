using System.Globalization;

namespace GeoAssets.Shared.Services.LayerStyle;

/// <summary>
/// The classification wizard's palettes (XD01-506) — Viridis, ColorBrewer's Blues, YlOrRd and Set2, a traffic light and the
/// user's own — and how a palette is turned into <c>n</c> class colors. Pure: a sequential palette is sampled evenly along its
/// anchors (linear RGB interpolation, first and last anchors included), a qualitative one hands its colors out in turn
/// (repeating past its length), a custom one draws nothing (<see cref="Colors"/> keeps the given colors).
/// </summary>
public static class LayerStylePalettes
{
    /// <summary>Viridis (perceptually uniform, color-blind safe).</summary>
    public const string ViridisId = "viridis";

    /// <summary>ColorBrewer Blues.</summary>
    public const string BluesId = "blues";

    /// <summary>ColorBrewer YlOrRd.</summary>
    public const string YlOrRdId = "ylorrd";

    /// <summary>ColorBrewer Set2 (qualitative).</summary>
    public const string Set2Id = "set2";

    /// <summary>Green → yellow → red.</summary>
    public const string TrafficLightId = "traffic-light";

    /// <summary>The user's own colors.</summary>
    public const string CustomId = "custom";

    /// <summary>The color a class gets when nothing else gives one.</summary>
    public const string FallbackColor = "#888888";

    /// <summary>Every palette, in the order the wizard lists them.</summary>
    public static IReadOnlyList<LayerStylePalette> All { get; } =
    [
        new(ViridisId, "layerStyle.palette.viridis", LayerStylePaletteKind.Sequential,
            ["#440154", "#482878", "#3e4989", "#31688e", "#26828e", "#1f9e89", "#35b779", "#6ece58", "#b5de2b", "#fde725"]),
        new(BluesId, "layerStyle.palette.blues", LayerStylePaletteKind.Sequential,
            ["#deebf7", "#c6dbef", "#9ecae1", "#6baed6", "#4292c6", "#2171b5", "#08519c", "#08306b"]),
        new(YlOrRdId, "layerStyle.palette.ylorrd", LayerStylePaletteKind.Sequential,
            ["#ffeda0", "#fed976", "#feb24c", "#fd8d3c", "#fc4e2a", "#e31a1c", "#bd0026", "#800026"]),
        new(Set2Id, "layerStyle.palette.set2", LayerStylePaletteKind.Qualitative,
            ["#66c2a5", "#fc8d62", "#8da0cb", "#e78ac3", "#a6d854", "#ffd92f", "#e5c494", "#b3b3b3"]),
        new(TrafficLightId, "layerStyle.palette.trafficLight", LayerStylePaletteKind.Sequential,
            ["#1a9850", "#91cf60", "#fee08b", "#fc8d59", "#d73027"]),
        new(CustomId, "layerStyle.palette.custom", LayerStylePaletteKind.Custom, []),
    ];

    /// <summary>The palette <paramref name="id"/> (ignoring case); <c>null</c> when there is none.</summary>
    public static LayerStylePalette? Find(string? id) =>
        All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// <paramref name="count"/> colors of the palette <paramref name="paletteId"/>. A custom or unknown palette keeps
    /// <paramref name="current"/>'s colors (by position; <see cref="FallbackColor"/> past its end).
    /// </summary>
    public static IReadOnlyList<string> Colors(string? paletteId, int count, IReadOnlyList<string>? current = null)
    {
        if (count <= 0) return [];
        var palette = Find(paletteId);
        return palette switch
        {
            { Kind: LayerStylePaletteKind.Sequential } => Sample(palette.Anchors, count),
            { Kind: LayerStylePaletteKind.Qualitative } => [.. Enumerable.Range(0, count).Select(i => palette.Anchors[i % palette.Anchors.Count])],
            _ => [.. Enumerable.Range(0, count).Select(i => current is not null && i < current.Count ? current[i] : FallbackColor)],
        };
    }

    /// <summary>The palette suited to a method by default: Set2 for categories, Viridis for ranges.</summary>
    public static string DefaultFor(bool categories) => categories ? Set2Id : ViridisId;

    /// <summary><paramref name="count"/> colors sampled evenly along <paramref name="anchors"/>, both ends included.</summary>
    public static IReadOnlyList<string> Sample(IReadOnlyList<string> anchors, int count)
    {
        ArgumentNullException.ThrowIfNull(anchors);
        if (count <= 0 || anchors.Count == 0) return [];
        if (anchors.Count == 1 || count == 1) return [.. Enumerable.Repeat(anchors[0], count)];

        var rgb = anchors.Select(Parse).ToList();
        var colors = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            var position = (double)i / (count - 1) * (rgb.Count - 1);
            var lower = Math.Min((int)Math.Floor(position), rgb.Count - 2);
            var t = position - lower;
            colors.Add(Format(Lerp(rgb[lower], rgb[lower + 1], t)));
        }

        return colors;
    }

    private static (int R, int G, int B) Parse(string hex)
    {
        var value = hex.TrimStart('#');
        if (value.Length != 6 || !int.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var packed))
            return (0x88, 0x88, 0x88);
        return ((packed >> 16) & 0xff, (packed >> 8) & 0xff, packed & 0xff);
    }

    private static (int R, int G, int B) Lerp((int R, int G, int B) a, (int R, int G, int B) b, double t) =>
        (Channel(a.R, b.R, t), Channel(a.G, b.G, t), Channel(a.B, b.B, t));

    private static int Channel(int a, int b, double t) => (int)Math.Round(a + ((b - a) * t), MidpointRounding.AwayFromZero);

    private static string Format((int R, int G, int B) c) =>
        string.Create(CultureInfo.InvariantCulture, $"#{c.R:x2}{c.G:x2}{c.B:x2}");
}
