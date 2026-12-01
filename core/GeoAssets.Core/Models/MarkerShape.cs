using System.Text.Json.Serialization;

namespace GeoAssets.Core.Models;

/// <summary>
/// The shape a point is drawn as (XD01-509) — on <see cref="Layer.MarkerShape"/>, <see cref="AssetType.MarkerShape"/> and
/// <see cref="ProjectStyleOverride.MarkerShape"/>. Serialized as <c>circle|square|triangle|diamond|star|cross|icon</c>.
/// <see cref="Icon"/> draws the style's <see cref="Layer.IconUrl"/>; every other shape is drawn in the style's colors and
/// radius. Resolved by <see cref="MarkerShapes"/>.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<MarkerShape>))]
public enum MarkerShape
{
    /// <summary>A circle — the default.</summary>
    [JsonStringEnumMemberName("circle")]
    Circle,

    /// <summary>A square.</summary>
    [JsonStringEnumMemberName("square")]
    Square,

    /// <summary>A triangle, pointing up.</summary>
    [JsonStringEnumMemberName("triangle")]
    Triangle,

    /// <summary>A square standing on a corner.</summary>
    [JsonStringEnumMemberName("diamond")]
    Diamond,

    /// <summary>A five-pointed star, pointing up.</summary>
    [JsonStringEnumMemberName("star")]
    Star,

    /// <summary>A plus sign.</summary>
    [JsonStringEnumMemberName("cross")]
    Cross,

    /// <summary>The style's icon image (<see cref="Layer.IconUrl"/>).</summary>
    [JsonStringEnumMemberName("icon")]
    Icon,
}
