namespace GeoAssets.Shared.Services.LayerStyle;

/// <summary>
/// The dash patterns the style drawer offers (XD01-506), as <see cref="Core.Models.ProjectStyleOverride.DashArray"/> values:
/// <c>null</c> inherits the layer's, <c>""</c> is solid over a dashed layer.
/// </summary>
public static class LayerStyleDashPresets
{
    /// <summary>The preset ids, in the order they are listed, with their dash arrays.</summary>
    public static IReadOnlyList<(string Id, string? DashArray)> All { get; } =
    [
        ("inherit", null),
        ("solid", ""),
        ("dashed", "8, 6"),
        ("dotted", "2, 6"),
        ("dashDot", "8, 4, 2, 4"),
    ];

    /// <summary>The id of the preset <paramref name="dashArray"/> is, ignoring spaces; <c>"custom"</c> when none is.</summary>
    public static string IdOf(string? dashArray)
    {
        if (dashArray is null) return "inherit";
        var compact = Compact(dashArray);
        foreach (var (id, value) in All)
        {
            if (value is not null && string.Equals(Compact(value), compact, StringComparison.Ordinal)) return id;
        }

        return "custom";
    }

    /// <summary>The dash array of the preset <paramref name="id"/>; <paramref name="current"/> for an unknown id (custom).</summary>
    public static string? DashArrayOf(string? id, string? current)
    {
        foreach (var (presetId, value) in All)
        {
            if (string.Equals(presetId, id, StringComparison.Ordinal)) return value;
        }

        return current;
    }

    private static string Compact(string value) => value.Replace(" ", string.Empty, StringComparison.Ordinal);
}
