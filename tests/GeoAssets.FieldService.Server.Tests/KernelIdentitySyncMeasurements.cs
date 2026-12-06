using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using GeoAssets.Workflow.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace GeoAssets.FieldService.Server.Tests;

/// <summary>The <c>geoassets.fieldservice.kernel_identity_sync</c> measurements of one host (its own <see cref="IMeterFactory"/>).</summary>
internal sealed class KernelIdentitySyncMeasurements : IDisposable
{
    private readonly MeterListener _listener = new();

    public KernelIdentitySyncMeasurements(IServiceProvider services)
    {
        var meterFactory = services.GetRequiredService<IMeterFactory>();
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (string.Equals(instrument.Name, KernelIdentitySyncMetrics.CounterName, StringComparison.Ordinal) && ReferenceEquals(instrument.Meter.Scope, meterFactory))
                listener.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            string? feed = null, outcome = null;
            foreach (var tag in tags)
            {
                if (string.Equals(tag.Key, "feed", StringComparison.Ordinal)) feed = tag.Value as string;
                else if (string.Equals(tag.Key, "outcome", StringComparison.Ordinal)) outcome = tag.Value as string;
            }

            Counted.Enqueue((feed ?? string.Empty, outcome ?? string.Empty, value));
        });
        _listener.Start();
    }

    public ConcurrentQueue<(string Feed, string Outcome, long Value)> Counted { get; } = new();

    public long Count(string feed, string outcome) =>
        Counted.Where(c => string.Equals(c.Feed, feed, StringComparison.Ordinal) && string.Equals(c.Outcome, outcome, StringComparison.Ordinal)).Sum(c => c.Value);

    public void Dispose() => _listener.Dispose();
}
