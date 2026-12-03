using OpenTelemetry.Metrics;

namespace GeoAssets.Observability.Integration.Tests.Metrics;

/// <summary>
/// Where an exported metric's name is read outside the code: its Prometheus form (what the collector's Prometheus exporter
/// and the alert rules of <c>deploy/otel/alerts/</c> name it) and the repository files that name it.
/// </summary>
internal static class MetricContract
{
    /// <summary>
    /// The Prometheus name of <paramref name="metric"/> by the OpenTelemetry → Prometheus rules the collector applies: dots to
    /// underscores, a unit suffix (<c>s</c> → <c>_seconds</c>; an annotation such as <c>{sagas}</c> adds none) and
    /// <c>_total</c> for a monotonic counter.
    /// </summary>
    public static string PrometheusName(MetricSnapshot metric)
    {
        ArgumentNullException.ThrowIfNull(metric);

        var name = metric.Name.Replace('.', '_');
        if (string.Equals(metric.Unit, "s", StringComparison.Ordinal) && !name.EndsWith("_seconds", StringComparison.Ordinal))
            name += "_seconds";
        if (metric.MetricType is MetricType.LongSum or MetricType.DoubleSum)
            name += "_total";
        return name;
    }

    /// <summary>The text of <paramref name="relativePath"/> in the repository this test was built from.</summary>
    public static string RepositoryFile(string relativePath)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "GeoAssets.sln")))
                return File.ReadAllText(Path.Combine(directory.FullName, relativePath));
        }

        throw new InvalidOperationException($"No GeoAssets.sln above {AppContext.BaseDirectory}.");
    }
}
