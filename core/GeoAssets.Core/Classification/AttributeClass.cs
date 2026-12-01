namespace GeoAssets.Core.Classification;

/// <summary>
/// One class of an <see cref="AttributeClassification"/> (XD01-502): a distinct value (<see cref="Value"/>,
/// <see cref="AttributeClassificationMethod.UniqueValues"/>) or a numeric range (<see cref="Min"/>–<see cref="Max"/>,
/// <see cref="AttributeClassificationMethod.EqualInterval"/>/<see cref="AttributeClassificationMethod.Quantiles"/>), with
/// how many features fall in it.
/// </summary>
/// <param name="Value">The attribute value, as stored; <c>null</c> for a range.</param>
/// <param name="Min">The range's inclusive lower bound; <c>null</c> for a distinct value.</param>
/// <param name="Max">The range's upper bound — exclusive, except for the last range, whose is inclusive; <c>null</c> for a distinct value.</param>
/// <param name="Count">How many features fall in the class.</param>
public sealed record AttributeClass(string? Value, double? Min, double? Max, long Count)
{
    /// <summary>The class of the distinct value <paramref name="value"/>.</summary>
    public static AttributeClass Category(string value, long count) => new(value, null, null, count);

    /// <summary>The class of the range <paramref name="min"/>–<paramref name="max"/>.</summary>
    public static AttributeClass Range(double min, double max, long count) => new(null, min, max, count);
}
