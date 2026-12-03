namespace GeoAssets.E2E.ServiceOrders.Infrastructure;

/// <summary>
/// A test that reads the stack's traces from grafana/otel-lgtm: it runs only when the stack was started with
/// <c>scripts/test-e2e.sh --observability</c> (<c>E2E_OTLP_EXPORT=true</c>), and skips with that reason otherwise.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
internal sealed class ObservabilityFactAttribute : FactAttribute
{
    public const string NotExportedReason =
        "The stack exports no traces: start it with `scripts/test-e2e.sh --suite orders --observability` (grafana/otel-lgtm).";

    public ObservabilityFactAttribute()
    {
        if (!E2ESettings.IsConfigured)
            Skip = E2ESettings.NotConfiguredReason;
        else if (!E2ESettings.IsObservabilityExported)
            Skip = NotExportedReason;
    }
}
