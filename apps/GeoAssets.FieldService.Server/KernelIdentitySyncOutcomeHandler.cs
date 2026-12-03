using System.Net;

namespace GeoAssets.FieldService.Server;

/// <summary>
/// Observes every request of the kernel identity sync feeds (XD01-560) — the outermost handler of
/// <see cref="HttpOrganizationGrantSyncClient.HttpClientName"/>, around <see cref="ServiceCallerBearerTokenHandler"/> — and
/// records how it ended in <see cref="KernelIdentitySyncState"/> and <see cref="KernelIdentitySyncMetrics"/>; it never changes
/// the request, the response or the exception. A feed whose requests the kernel keeps refusing
/// (<see cref="KernelIdentitySyncState.PersistentAuthFailureThreshold"/> in a row) is logged once as a warning, and once
/// more as information when it is accepted again.
/// </summary>
internal sealed partial class KernelIdentitySyncOutcomeHandler(
    KernelIdentitySyncState state,
    KernelIdentitySyncMetrics metrics,
    TimeProvider timeProvider,
    ILogger<KernelIdentitySyncOutcomeHandler> logger) : DelegatingHandler
{
    /// <summary>The feed of the kernel's <c>GET /api/identity/organization-grants/sync</c>.</summary>
    public const string OrganizationGrantsFeed = "organization-grants";

    /// <summary>The feed of the kernel's <c>GET /api/identity/scoped-role-assignments/sync</c>.</summary>
    public const string ScopedRoleAssignmentsFeed = "scoped-role-assignments";

    /// <summary>Any other path (the client is only meant for the two feeds above).</summary>
    public const string OtherFeed = "other";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var feed = FeedOf(request.RequestUri);
        HttpResponseMessage response;
        try
        {
            response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (ServiceCallerTokenUnavailableException ex)
        {
            Record(feed, KernelIdentitySyncOutcome.TokenUnavailable, ex.InnerException?.Message ?? ex.Message);
            throw;
        }
        catch (HttpRequestException ex)
        {
            Record(feed, KernelIdentitySyncOutcome.Failed, ex.Message);
            throw;
        }

        var outcome = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => KernelIdentitySyncOutcome.Unauthorized,
            HttpStatusCode.Forbidden => KernelIdentitySyncOutcome.Forbidden,
            _ when response.IsSuccessStatusCode => KernelIdentitySyncOutcome.Synced,
            _ => KernelIdentitySyncOutcome.Failed,
        };
        Record(feed, outcome, $"{(int)response.StatusCode} {response.StatusCode}");
        return response;
    }

    /// <summary>The feed a sync URL (<c>…/{feed}/sync?after=&amp;take=</c>) reads: one of the two known feeds, else <see cref="OtherFeed"/>.</summary>
    public static string FeedOf(Uri? uri)
    {
        var segments = uri is { IsAbsoluteUri: true } ? uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries) : [];
        return segments is [.., var feed, "sync"] && feed is OrganizationGrantsFeed or ScopedRoleAssignmentsFeed ? feed : OtherFeed;
    }

    private void Record(string feed, KernelIdentitySyncOutcome outcome, string error)
    {
        metrics.Record(feed, outcome);
        var (previous, current) = state.Record(feed, outcome, timeProvider.GetUtcNow(), error);
        var wasRejected = previous?.IsPersistentlyRejected == true;
        if (current.IsPersistentlyRejected && !wasRejected)
        {
            LogPersistentlyRejected(logger, feed, current.ConsecutiveAuthFailures, error);
        }
        else if (wasRejected && outcome == KernelIdentitySyncOutcome.Synced)
        {
            LogRecovered(logger, feed);
        }
    }

    [LoggerMessage(
        EventId = 5601,
        Level = LogLevel.Warning,
        Message = "The kernel has refused the '{Feed}' identity sync {Failures} times in a row ({Error}); its mirror is no longer " +
            "updated. Check ServiceAuth (client id, secret, scope) and that this host's app registration holds the GeoAssets.ServiceCaller app role.")]
    private static partial void LogPersistentlyRejected(ILogger logger, string feed, int failures, string error);

    [LoggerMessage(EventId = 5602, Level = LogLevel.Information, Message = "The kernel accepts the '{Feed}' identity sync again.")]
    private static partial void LogRecovered(ILogger logger, string feed);
}
