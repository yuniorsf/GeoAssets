using System.Text.Json.Serialization;

namespace GeoAssets.Core.Models;

/// <summary>
/// Which point of a <see cref="ProjectMarkerSymbol"/> sits on the feature (XD01-511); serialized <c>center|bottom</c>. The
/// shape turns about it.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<MarkerSymbolAnchor>))]
public enum MarkerSymbolAnchor
{
    /// <summary>The centre of the shape's box — as a built-in shape.</summary>
    [JsonStringEnumMemberName("center")]
    Center,

    /// <summary>The middle of the box's bottom edge — a pin's tip.</summary>
    [JsonStringEnumMemberName("bottom")]
    Bottom,
}
