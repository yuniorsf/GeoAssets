using System.Diagnostics.Metrics;
using GeoAssets.Server.Modules.PostgresSpatial;

namespace GeoAssets.Server.Tests.FeatureCaches;

/// <summary>
/// Captures the measurements of <see cref="FeatureCacheMetrics"/>' instruments (XD01-508) while it lives. The instruments
/// are process-wide, so a test reads them as counts of a tag combination — and, for anything another host in this
/// assembly could also record, as at-least counts.
/// </summary>
internal sealed class FeatureCacheMeasurements : IDisposable
{
    private static readonly string[] Names =
    [
        FeatureCacheMetrics.ReceivedName, FeatureCacheMetrics.RefreshesName, FeatureCacheMetrics.RefreshDurationName, FeatureCacheMetrics.ReconnectsName,
    ];

    private readonly MeterListener _listener = new();
    private readonly Lock _gate = new();
    private readonly List<(string Name, double Value, Dictionary<string, string?> Tags)> _measurements = [];

    public FeatureCacheMeasurements()
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (string.Equals(instrument.Meter.Name, FeatureCacheMetrics.MeterName, StringComparison.Ordinal)
                && Names.Contains(instrument.Name, StringComparer.Ordinal))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Record(instrument.Name, value, tags));
        _listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Record(instrument.Name, value, tags));
        _listener.Start();
    }

    /// <summary>How many measurements of <paramref name="name"/> carried every tag of <paramref name="tags"/> (as <c>key=value</c>).</summary>
    public int Count(string name, params string[] tags)
    {
        var wanted = tags.Select(t => t.Split('=', 2)).ToList();
        lock (_gate)
        {
            return _measurements.Count(m => string.Equals(m.Name, name, StringComparison.Ordinal)
                && wanted.All(w => m.Tags.TryGetValue(w[0], out var value) && string.Equals(value, w[1], StringComparison.Ordinal)));
        }
    }

    public void Dispose() => _listener.Dispose();

    private void Record(string name, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var copied = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var tag in tags)
            copied[tag.Key] = tag.Value as string;

        lock (_gate) _measurements.Add((name, value, copied));
    }
}
