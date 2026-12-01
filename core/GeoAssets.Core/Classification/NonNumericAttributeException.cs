using System.Globalization;

namespace GeoAssets.Core.Classification;

/// <summary>
/// Thrown by <see cref="IAttributeClassificationQuery.ClassifyAsync"/> (XD01-502) when a numeric method
/// (<see cref="AttributeClassificationMethod.EqualInterval"/>, <see cref="AttributeClassificationMethod.Quantiles"/>) meets
/// a value of the field that is not a finite decimal number (<c>-?digits[.digits][e±digits]</c>, magnitude within
/// 1e-300–1e300 or zero, surrounding whitespace ignored): the field cannot be split into ranges.
/// </summary>
public sealed class NonNumericAttributeException : InvalidOperationException
{
    public NonNumericAttributeException(string assetTypeId, string field, long nonNumericCount, long totalCount)
        : base(string.Create(
            CultureInfo.InvariantCulture,
            $"The attribute '{field}' of asset type '{assetTypeId}' is not numeric: {nonNumericCount} of its {totalCount} values are not numbers."))
    {
        AssetTypeId = assetTypeId;
        Field = field;
        NonNumericCount = nonNumericCount;
        TotalCount = totalCount;
    }

    public NonNumericAttributeException()
    {
    }

    public NonNumericAttributeException(string message) : base(message)
    {
    }

    public NonNumericAttributeException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The asset type classified.</summary>
    public string? AssetTypeId { get; }

    /// <summary>The field that is not numeric.</summary>
    public string? Field { get; }

    /// <summary>How many of the field's values are not numbers.</summary>
    public long NonNumericCount { get; }

    /// <summary>How many of the type's features in scope have the field.</summary>
    public long TotalCount { get; }
}
