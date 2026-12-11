using System.Text.Json;

namespace GeoAssets.FieldService.FieldWork;

/// <summary>
/// XD01-651: the field-work measurement convention — a <c>measurements</c> order attribute holding a JSON list of
/// <see cref="FieldWorkMeasurement"/> (<c>key</c>, <c>value</c>, <c>unit</c>, <c>takenAtUtc</c>), in the order taken.
/// </summary>
public static class FieldWorkMeasurements
{
    public const string AttributeKey = "measurements";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The measurements in <paramref name="attributes"/>; none when the attribute is missing or unreadable.</summary>
    public static IReadOnlyList<FieldWorkMeasurement> Read(IReadOnlyDictionary<string, string> attributes)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        if (!attributes.TryGetValue(AttributeKey, out var json) || string.IsNullOrWhiteSpace(json)) return [];

        try
        {
            return JsonSerializer.Deserialize<List<FieldWorkMeasurement>>(json, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The attribute value with <paramref name="measurement"/> appended to those already in <paramref name="attributes"/>.</summary>
    public static string Append(IReadOnlyDictionary<string, string> attributes, FieldWorkMeasurement measurement)
    {
        ArgumentNullException.ThrowIfNull(measurement);
        ArgumentException.ThrowIfNullOrWhiteSpace(measurement.Key);
        ArgumentException.ThrowIfNullOrWhiteSpace(measurement.Unit);
        if (!double.IsFinite(measurement.Value))
            throw new ArgumentOutOfRangeException(nameof(measurement), measurement.Value, "A measurement's value must be a finite number.");

        return JsonSerializer.Serialize<List<FieldWorkMeasurement>>([.. Read(attributes), measurement], Json);
    }
}
