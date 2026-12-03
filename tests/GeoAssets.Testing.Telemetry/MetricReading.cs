namespace GeoAssets.Testing.Telemetry;

/// <summary>
/// One exported point of a metric: its tags (ordinal keys) and its value — a counter's sum, a gauge's last value, or a
/// histogram's sum with <see cref="Count"/> its number of recordings (1 for the other kinds).
/// </summary>
public sealed record MetricReading(IReadOnlyDictionary<string, object?> Tags, double Value, long Count)
{
    /// <summary>The tags as <c>key=value</c> strings, ordinal-sorted — a stable shape to compare a tag set against.</summary>
    public IReadOnlyList<string> TagPairs =>
        [.. Tags.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => $"{t.Key}={Convert.ToString(t.Value, System.Globalization.CultureInfo.InvariantCulture)}")];
}
