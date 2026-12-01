using System.Globalization;
using GeoAssets.Core.Classification;
using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Services.LayerStyle;

/// <summary>
/// Turns the server's classes (XD01-502) into a Project's static <see cref="ProjectClassificationScheme"/> (XD01-506) and
/// re-colors one. Pure.
/// </summary>
public static class LayerClassificationSchemes
{
    /// <summary>The fewest classes the wizard asks for.</summary>
    public const int MinClassCount = 2;

    /// <summary>The most classes the wizard asks for (the endpoint allows more; a legend of more is unreadable).</summary>
    public const int MaxClassCount = 12;

    /// <summary>The server's method of <paramref name="method"/>.</summary>
    public static AttributeClassificationMethod ToRequestMethod(ProjectClassificationMethod method) => method switch
    {
        ProjectClassificationMethod.EqualInterval => AttributeClassificationMethod.EqualInterval,
        ProjectClassificationMethod.Quantiles => AttributeClassificationMethod.Quantiles,
        _ => AttributeClassificationMethod.UniqueValues,
    };

    /// <summary>
    /// The request for <paramref name="field"/> by <paramref name="method"/> into <paramref name="classCount"/> classes
    /// (clamped to <see cref="MinClassCount"/>–<see cref="MaxClassCount"/>): ranges ask for that many classes, unique values
    /// for at most that many categories.
    /// </summary>
    public static AttributeClassificationRequest Request(string field, ProjectClassificationMethod method, int classCount)
    {
        ArgumentNullException.ThrowIfNull(field);
        var count = Math.Clamp(classCount, MinClassCount, MaxClassCount);
        return method == ProjectClassificationMethod.UniqueValues
            ? new AttributeClassificationRequest(field.Trim(), AttributeClassificationMethod.UniqueValues, MaxCategories: count)
            : new AttributeClassificationRequest(field.Trim(), ToRequestMethod(method), Classes: count);
    }

    /// <summary>
    /// The scheme of <paramref name="classification"/>: one class per server class, in its order, labelled by its value or
    /// its range (formatted with <paramref name="format"/>), colored from <paramref name="paletteId"/>, visible and
    /// selectable, with its count.
    /// </summary>
    public static ProjectClassificationScheme Build(
        AttributeClassification classification,
        string? tenantDomain,
        Guid assetTypeId,
        ProjectClassificationMethod method,
        string paletteId,
        double? minSize,
        double? maxSize,
        IFormatProvider? format = null)
    {
        ArgumentNullException.ThrowIfNull(classification);
        var colors = LayerStylePalettes.Colors(paletteId, classification.Classes.Count);
        var classes = classification.Classes.Select((cls, i) => new ProjectClassificationClass
        {
            Value = cls.Value,
            Min = cls.Value is null ? cls.Min : null,
            Max = cls.Value is null ? cls.Max : null,
            Label = LabelOf(cls, format),
            Color = colors[i],
            Count = cls.Count,
        }).ToList();

        return new ProjectClassificationScheme
        {
            TenantDomain = tenantDomain,
            AssetTypeId = assetTypeId,
            FieldName = classification.Field,
            Method = method,
            PaletteId = paletteId,
            MinSize = minSize,
            MaxSize = maxSize,
            Classes = classes,
        };
    }

    /// <summary>Re-colors every class of <paramref name="scheme"/> from <paramref name="paletteId"/> (a custom palette keeps them).</summary>
    public static void Recolor(ProjectClassificationScheme scheme, string paletteId)
    {
        ArgumentNullException.ThrowIfNull(scheme);
        var colors = LayerStylePalettes.Colors(paletteId, scheme.Classes.Count, [.. scheme.Classes.Select(c => c.Color)]);
        for (var i = 0; i < scheme.Classes.Count; i++) scheme.Classes[i].Color = colors[i];
        scheme.PaletteId = paletteId;
    }

    /// <summary>A class's legend text: its value, else <c>min – max</c>.</summary>
    public static string LabelOf(AttributeClass cls, IFormatProvider? format = null)
    {
        ArgumentNullException.ThrowIfNull(cls);
        if (cls.Value is not null) return cls.Value;
        var provider = format ?? CultureInfo.InvariantCulture;
        return string.Format(provider, "{0} – {1}", Number(cls.Min, provider), Number(cls.Max, provider));
    }

    private static string Number(double? value, IFormatProvider provider) =>
        value is { } v ? Math.Round(v, 4).ToString("0.####", provider) : "?";
}
