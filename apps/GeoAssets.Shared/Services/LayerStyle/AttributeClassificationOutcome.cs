using GeoAssets.Core.Classification;

namespace GeoAssets.Shared.Services.LayerStyle;

/// <summary>The answer of <see cref="IAttributeClassificationClient.ClassifyAsync"/> (XD01-506): the classes, or why there are none.</summary>
/// <param name="Classification">The server's classes; <c>null</c> when it failed.</param>
/// <param name="Failure">Why it failed; <c>null</c> when it succeeded.</param>
/// <param name="Detail">The server's problem detail, when it sent one.</param>
public sealed record AttributeClassificationOutcome(
    AttributeClassification? Classification,
    AttributeClassificationFailure? Failure,
    string? Detail = null)
{
    /// <summary>A successful outcome.</summary>
    public static AttributeClassificationOutcome Success(AttributeClassification classification) => new(classification, null);

    /// <summary>A failed outcome.</summary>
    public static AttributeClassificationOutcome Failed(AttributeClassificationFailure failure, string? detail = null) =>
        new(null, failure, detail);
}
