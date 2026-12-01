namespace GeoAssets.Core.Classification;

/// <summary>
/// Read port for a layer's attribute classification (XD01-502, epic XD01-499): the class breaks of one custom attribute
/// over one asset type's features and how many features each class holds, computed where the features are — a distributor
/// silo has millions, so a client never enumerates them. Scoped like the map's reads: the request's organization's
/// features, the shared ones and those the request's grants reach.
///
/// <para><b>Contract.</b> A feature counts when it is of the asset type and its attribute has a non-blank value. A
/// request whose <see cref="AttributeClassificationRequest.FindDefect"/> is not <c>null</c> throws
/// <see cref="ArgumentException"/>; a numeric method over a field with a value that is not a number throws
/// <see cref="NonNumericAttributeException"/>; a request already cancelled throws <see cref="OperationCanceledException"/>
/// before reading; a read past the store's own time limit throws <see cref="TimeoutException"/>. No feature with the
/// attribute is a classification with no classes. <see cref="AttributeClassRanges"/> builds the ranges from the store's
/// breaks and counts.</para>
/// </summary>
public interface IAttributeClassificationQuery
{
    /// <summary>Classifies <paramref name="request"/>'s field over <paramref name="assetTypeId"/>'s features in scope.</summary>
    Task<AttributeClassification> ClassifyAsync(string assetTypeId, AttributeClassificationRequest request, CancellationToken ct);
}
