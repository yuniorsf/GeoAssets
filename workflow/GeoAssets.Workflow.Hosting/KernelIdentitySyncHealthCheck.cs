using System.Globalization;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace GeoAssets.Workflow.Hosting;

/// <summary>
/// The <c>kernel-identity-sync</c> health check (XD01-560): <see cref="HealthStatus.Degraded"/> while the kernel persistently
/// refuses this host's credentials on an identity sync feed (<see cref="KernelIdentitySyncFeedSnapshot.IsPersistentlyRejected"/>)
/// — the organization-grant and scoped-role mirrors that decide cross-organization access then go stale —, Healthy otherwise.
/// Tagged <see cref="ReadinessTag"/>, so <c>/readyz</c> answers 503 while it is Degraded and <c>/healthz</c> (liveness) still
/// 200: a credential problem is not fixed by restarting the host. A kernel outage is not Degraded here — it heals by itself
/// and is counted on <see cref="KernelIdentitySyncMetrics"/> like every request.
/// </summary>
internal sealed class KernelIdentitySyncHealthCheck(KernelIdentitySyncState state) : IHealthCheck
{
    public const string Name = "kernel-identity-sync";

    /// <summary>The tag of the checks <c>/readyz</c> evaluates (the chassis' <see cref="VerticalRegistrationHealthCheck.ReadinessTag"/>).</summary>
    public const string ReadinessTag = VerticalRegistrationHealthCheck.ReadinessTag;

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var feeds = state.Feeds;
        var data = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var feed in feeds)
        {
            data[$"{feed.Feed}.lastOutcome"] = KernelIdentitySyncMetrics.TagOf(feed.LastOutcome);
            data[$"{feed.Feed}.consecutiveAuthFailures"] = feed.ConsecutiveAuthFailures;
            data[$"{feed.Feed}.at"] = feed.At.ToString("O", CultureInfo.InvariantCulture);
        }

        var rejected = feeds.Where(f => f.IsPersistentlyRejected).ToList();
        return Task.FromResult(rejected.Count == 0
            ? HealthCheckResult.Healthy("The kernel accepts this host's identity sync requests.", data)
            : HealthCheckResult.Degraded(
                "The kernel refuses this host's identity sync: "
                + string.Join("; ", rejected.Select(f => $"{f.Feed} ({f.LastError}, {f.ConsecutiveAuthFailures} in a row)"))
                + ". Check ServiceAuth and the GeoAssets.ServiceCaller app role.",
                data: data));
    }
}
