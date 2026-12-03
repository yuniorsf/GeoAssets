using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace GeoAssets.Testing.Telemetry;

/// <summary>Registration of a <see cref="TelemetryCapture"/> into a host whose pipeline is already composed.</summary>
public static class TelemetryCaptureServiceCollectionExtensions
{
    /// <summary>
    /// Adds in-memory exporters to the host's own tracer and meter providers (the ones <c>AddGeoAssetsObservability</c>
    /// builds — sources, meters, instrumentation, sampler and resource unchanged) and records the <c>traceparent</c> of every
    /// request the host receives. Call it from <c>ConfigureTestServices</c>.
    /// </summary>
    public static IServiceCollection AddTelemetryCapture(this IServiceCollection services, TelemetryCapture capture)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(capture);

        services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(capture.SpanSink));
        services.ConfigureOpenTelemetryMeterProvider(metrics => metrics.AddInMemoryExporter(
            capture.MetricSink,
            reader => reader.TemporalityPreference = MetricReaderTemporalityPreference.Cumulative));
        services.AddSingleton<IStartupFilter>(new IncomingTraceparentRecorder(capture));
        return services;
    }
}
