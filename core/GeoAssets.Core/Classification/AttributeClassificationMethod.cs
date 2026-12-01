using System.Text.Json.Serialization;

namespace GeoAssets.Core.Classification;

/// <summary>
/// How <see cref="IAttributeClassificationQuery"/> splits a custom attribute's values into classes (XD01-502).
/// Serialized as <c>uniqueValues|equalInterval|quantiles</c>.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<AttributeClassificationMethod>))]
public enum AttributeClassificationMethod
{
    /// <summary>One class per distinct value, the most frequent first.</summary>
    [JsonStringEnumMemberName("uniqueValues")]
    UniqueValues,

    /// <summary>Numeric ranges of equal width between the smallest and the largest value.</summary>
    [JsonStringEnumMemberName("equalInterval")]
    EqualInterval,

    /// <summary>Numeric ranges holding about the same number of features each.</summary>
    [JsonStringEnumMemberName("quantiles")]
    Quantiles,
}
