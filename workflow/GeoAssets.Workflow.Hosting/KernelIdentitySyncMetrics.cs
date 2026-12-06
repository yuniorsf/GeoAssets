using System.Diagnostics.Metrics;
using GeoAssets.Infrastructure.Observability;

namespace GeoAssets.Workflow.Hosting;

/// <summary>
/// The <c>geoassets.fieldservice.kernel_identity_sync</c> counter (XD01-560): one count per request of a kernel identity
/// sync feed, tagged <c>feed</c> = <c>organization-grants</c>|<c>scoped-role-assignments</c> and <c>outcome</c> =
/// <c>synced</c>|<c>unauthorized</c>|<c>forbidden</c>|<c>token-unavailable</c>|<c>failed</c> only. Created on the
/// <see cref="GeoAssetsMeter.MeterName"/> meter through <see cref="IMeterFactory"/>, so <c>AddGeoAssetsObservability</c>
/// exports it with the other domain metrics. Its name predates the chassis (XD01-603): every vertical host that runs the sync
/// counts on it, told apart by its <c>service.name</c>.
/// </summary>
internal sealed class KernelIdentitySyncMetrics
{
    public const string CounterName = "geoassets.fieldservice.kernel_identity_sync";

    /// <summary>The factory's meter: the factory owns and disposes it with the container.</summary>
    private readonly Meter _meter;

    private readonly Counter<long> _requests;

    public KernelIdentitySyncMetrics(IMeterFactory meterFactory)
    {
        ArgumentNullException.ThrowIfNull(meterFactory);

        _meter = meterFactory.Create(GeoAssetsMeter.MeterName);
        _requests = _meter.CreateCounter<long>(
            CounterName,
            unit: "{requests}",
            description: "Requests of the kernel's identity sync feeds by a vertical host (tags: feed, outcome=synced|unauthorized|forbidden|token-unavailable|failed).");
    }

    public void Record(string feed, KernelIdentitySyncOutcome outcome) =>
        _requests.Add(
            1,
            new KeyValuePair<string, object?>("feed", feed),
            new KeyValuePair<string, object?>("outcome", TagOf(outcome)));

    public static string TagOf(KernelIdentitySyncOutcome outcome) => outcome switch
    {
        KernelIdentitySyncOutcome.Synced => "synced",
        KernelIdentitySyncOutcome.Unauthorized => "unauthorized",
        KernelIdentitySyncOutcome.Forbidden => "forbidden",
        KernelIdentitySyncOutcome.TokenUnavailable => "token-unavailable",
        _ => "failed",
    };
}
