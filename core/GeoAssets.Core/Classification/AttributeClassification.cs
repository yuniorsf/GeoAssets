namespace GeoAssets.Core.Classification;

/// <summary>
/// The answer of <see cref="IAttributeClassificationQuery.ClassifyAsync"/> (XD01-502): the classes of
/// <paramref name="Field"/> over <paramref name="AssetTypeId"/>'s features in the caller's scope.
/// </summary>
/// <param name="AssetTypeId">The asset type classified.</param>
/// <param name="Field">The custom attribute classified.</param>
/// <param name="Method">How it was classified.</param>
/// <param name="TotalCount">How many of the type's features in scope have the attribute (a non-blank value).</param>
/// <param name="Truncated">Whether <see cref="AttributeClassificationMethod.UniqueValues"/> found more distinct values than it answers; always <c>false</c> for ranges.</param>
/// <param name="Classes">
/// The classes: distinct values by count descending, then value (ordinal); ranges in ascending order, as many as asked
/// (empty ones included), or a single <c>min = max</c> range when every value is the same. Empty when no feature has the
/// attribute.
/// </param>
public sealed record AttributeClassification(
    string AssetTypeId,
    string Field,
    AttributeClassificationMethod Method,
    long TotalCount,
    bool Truncated,
    IReadOnlyList<AttributeClass> Classes);
