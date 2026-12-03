using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;

namespace GeoAssets.Testing.Telemetry;

/// <summary>
/// What one host's real OpenTelemetry pipeline exported, captured by the in-memory exporters
/// <see cref="TelemetryCaptureServiceCollectionExtensions.AddTelemetryCapture"/> adds next to its own: every span that ended
/// (<see cref="Spans"/>), every metric snapshot (<see cref="Readings"/> after <see cref="Flush"/>) and the
/// <c>traceparent</c> of every request it received (<see cref="Incoming"/>).
///
/// <para>Hosts started in one process share the process' <see cref="ActivitySource"/>s and <c>Meter</c> names, so each
/// host's exporter sees the others' spans and same-named meters' measurements too: select spans by trace id and by what
/// identifies the hop (<c>url.path</c>, <c>server.port</c>), and run metric assertions with one host of a kind at a time.</para>
/// </summary>
public sealed class TelemetryCapture
{
    private readonly LockedCollection<Activity> _spans = new();
    private readonly LockedCollection<MetricSnapshot> _metrics = new();
    private readonly ConcurrentQueue<IncomingTraceparent> _incoming = new();

    /// <summary>The in-memory trace exporter's sink.</summary>
    public ICollection<Activity> SpanSink => _spans;

    /// <summary>The in-memory metric exporter's sink (snapshots: a later measurement never changes an exported one).</summary>
    public ICollection<MetricSnapshot> MetricSink => _metrics;

    public IReadOnlyList<Activity> Spans => _spans.Snapshot();

    public IReadOnlyList<IncomingTraceparent> Incoming => [.. _incoming];

    /// <summary>The ended spans of <paramref name="traceId"/>, de-duplicated by span id.</summary>
    public IReadOnlyList<Activity> SpansOf(ActivityTraceId traceId) =>
        [.. Spans.Where(s => s.TraceId == traceId).DistinctBy(s => s.SpanId)];

    internal void RecordIncoming(IncomingTraceparent request) => _incoming.Enqueue(request);

    /// <summary>Collects the host's metrics now: forces its <see cref="MeterProvider"/> to export to every reader, this capture's included.</summary>
    public static void Flush(IServiceProvider hostServices)
    {
        ArgumentNullException.ThrowIfNull(hostServices);
        if (!hostServices.GetRequiredService<MeterProvider>().ForceFlush(10_000))
            throw new InvalidOperationException("The host's MeterProvider did not flush within 10 s.");
    }

    /// <summary>The latest exported snapshot of the instrument <paramref name="name"/>; <c>null</c> when none was exported.</summary>
    public MetricSnapshot? Latest(string name) =>
        _metrics.Snapshot().LastOrDefault(m => string.Equals(m.Name, name, StringComparison.Ordinal));

    /// <summary>The points of <see cref="Latest"/>(<paramref name="name"/>); empty when none was exported.</summary>
    public IReadOnlyList<MetricReading> Readings(string name)
    {
        if (Latest(name) is not { } snapshot) return [];

        var readings = new List<MetricReading>(snapshot.MetricPoints.Count);
        foreach (var point in snapshot.MetricPoints)
        {
            var tags = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var tag in point.Tags) tags[tag.Key] = tag.Value;
            readings.Add(Read(snapshot.MetricType, point, tags));
        }

        return readings;
    }

    private static MetricReading Read(MetricType type, MetricPoint point, IReadOnlyDictionary<string, object?> tags) => type switch
    {
        MetricType.LongSum or MetricType.LongSumNonMonotonic => new MetricReading(tags, point.GetSumLong(), 1),
        MetricType.DoubleSum or MetricType.DoubleSumNonMonotonic => new MetricReading(tags, point.GetSumDouble(), 1),
        MetricType.LongGauge => new MetricReading(tags, point.GetGaugeLastValueLong(), 1),
        MetricType.DoubleGauge => new MetricReading(tags, point.GetGaugeLastValueDouble(), 1),
        MetricType.Histogram or MetricType.ExponentialHistogram => new MetricReading(tags, point.GetHistogramSum(), point.GetHistogramCount()),
        _ => throw new NotSupportedException($"Metric type {type} is not read by this capture."),
    };
}
