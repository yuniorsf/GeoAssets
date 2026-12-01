using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerLegend;

namespace GeoAssets.Shared.Services.LayerStyle;

/// <summary>Copies and normalizes <see cref="ProjectStyleOverride"/>s for the style drawer (XD01-506). Pure.</summary>
public static class LayerStyleOverrides
{
    /// <summary>A copy of <paramref name="style"/> (an empty override for <c>null</c>).</summary>
    public static ProjectStyleOverride Copy(ProjectStyleOverride? style) =>
        style is null
            ? new ProjectStyleOverride()
            : new ProjectStyleOverride
            {
                Color = style.Color,
                FillColor = style.FillColor,
                FillOpacity = style.FillOpacity,
                Weight = style.Weight,
                Radius = style.Radius,
                DashArray = style.DashArray,
                IconUrl = style.IconUrl,
                MarkerShape = style.MarkerShape,
                MarkerSymbolId = style.MarkerSymbolId,
                IconTint = style.IconTint,
                OffsetX = style.OffsetX,
                OffsetY = style.OffsetY,
                LineOffset = style.LineOffset,
                RotationAngle = style.RotationAngle,
                RotationField = style.RotationField,
            };

    /// <summary>
    /// <paramref name="style"/> as it is stored: a copy with blank colors, icon and rotation field read as inherited, or
    /// <c>null</c> when it changes nothing (<see cref="LayerLegendSwatches.Changes"/>). A blank dash pattern stays — it means
    /// "solid" over a dashed layer. A Project shape id (XD01-511) is kept only with <see cref="MarkerShape.Custom"/>.
    /// </summary>
    public static ProjectStyleOverride? Normalize(ProjectStyleOverride? style)
    {
        if (style is null) return null;
        var copy = Copy(style);
        copy.Color = NonBlank(copy.Color);
        copy.FillColor = NonBlank(copy.FillColor);
        copy.IconUrl = NonBlank(copy.IconUrl);
        copy.RotationField = NonBlank(copy.RotationField);
        copy.DashArray = copy.DashArray?.Trim();
        if (copy.MarkerShape != MarkerShape.Custom) copy.MarkerSymbolId = null;
        return LayerLegendSwatches.Changes(copy) ? copy : null;
    }

    /// <summary>Clears every member of <paramref name="style"/> (back to inheriting everything).</summary>
    public static void Clear(ProjectStyleOverride style)
    {
        ArgumentNullException.ThrowIfNull(style);
        style.Color = null;
        style.FillColor = null;
        style.FillOpacity = null;
        style.Weight = null;
        style.Radius = null;
        style.DashArray = null;
        style.IconUrl = null;
        style.MarkerShape = null;
        style.MarkerSymbolId = null;
        style.IconTint = null;
        style.OffsetX = null;
        style.OffsetY = null;
        style.LineOffset = null;
        style.RotationAngle = null;
        style.RotationField = null;
    }

    /// <summary>Clears the members a catalog <see cref="Layer"/> holds (color, fill, weight, radius, dash, icon, marker shape, icon tint) — what a
    /// promotion to the catalog bakes in; offset and rotation stay (no <see cref="Layer"/> member holds them), and so does a
    /// Project shape (XD01-511: the catalog can't name one — it stays the Project's override).</summary>
    public static void ClearCatalogMembers(ProjectStyleOverride style)
    {
        ArgumentNullException.ThrowIfNull(style);
        style.Color = null;
        style.FillColor = null;
        style.FillOpacity = null;
        style.Weight = null;
        style.Radius = null;
        style.DashArray = null;
        style.IconUrl = null;
        if (style.MarkerShape != MarkerShape.Custom)
        {
            style.MarkerShape = null;
            style.MarkerSymbolId = null;
        }

        style.IconTint = null;
    }

    /// <summary>Whether <paramref name="style"/> sets a member a catalog <see cref="Layer"/> holds.</summary>
    public static bool ChangesCatalogMembers(ProjectStyleOverride? style) =>
        style is not null
        && (NonBlank(style.Color) is not null || NonBlank(style.FillColor) is not null || style.FillOpacity is not null
            || style.Weight is not null || style.Radius is not null || style.DashArray is not null
            || NonBlank(style.IconUrl) is not null || MarkerShapes.Catalog(style.MarkerShape) is not null || style.IconTint is not null);

    /// <summary>Whether <paramref name="style"/> draws a Project shape (XD01-511) — a member Promote leaves as the Project's.</summary>
    public static bool UsesProjectShape(ProjectStyleOverride? style) => style is { MarkerShape: MarkerShape.Custom };

    private static string? NonBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
