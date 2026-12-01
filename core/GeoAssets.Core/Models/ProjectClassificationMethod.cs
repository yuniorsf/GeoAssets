using System.Text.Json.Serialization;

namespace GeoAssets.Core.Models;

/// <summary>How a <see cref="ProjectClassificationScheme"/> splits its field's values into classes (XD01-501).
/// Serialized as <c>uniqueValues|equalInterval|quantiles</c>.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProjectClassificationMethod>))]
public enum ProjectClassificationMethod
{
    /// <summary>One class per distinct value (<see cref="ProjectClassificationClass.Value"/>).</summary>
    [JsonStringEnumMemberName("uniqueValues")]
    UniqueValues,

    /// <summary>Numeric ranges of equal width (<see cref="ProjectClassificationClass.Min"/>/<see cref="ProjectClassificationClass.Max"/>).</summary>
    [JsonStringEnumMemberName("equalInterval")]
    EqualInterval,

    /// <summary>Numeric ranges holding about the same number of features each.</summary>
    [JsonStringEnumMemberName("quantiles")]
    Quantiles,
}
