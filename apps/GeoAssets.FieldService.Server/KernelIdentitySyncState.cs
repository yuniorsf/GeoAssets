namespace GeoAssets.FieldService.Server;

/// <summary>
/// Where this host's kernel identity sync feeds stand (XD01-560) — <c>organization-grants</c> and
/// <c>scoped-role-assignments</c>, polled by the chassis' sync workers through <see cref="HttpOrganizationGrantSyncClient"/>
/// and <see cref="HttpScopedRoleAssignmentSyncClient"/>. Written by <see cref="KernelIdentitySyncOutcomeHandler"/> per request,
/// read by <see cref="KernelIdentitySyncHealthCheck"/>; thread-safe.
/// <para>An authentication failure (<see cref="KernelIdentitySyncOutcome.Unauthorized"/>,
/// <see cref="KernelIdentitySyncOutcome.Forbidden"/>, <see cref="KernelIdentitySyncOutcome.TokenUnavailable"/>) counts towards
/// <see cref="PersistentAuthFailureThreshold"/>; a success resets it; any other failure (the kernel unreachable, a 5xx) leaves
/// it as it was — that is an outage, not a credential problem, and it heals by itself.</para>
/// </summary>
internal sealed class KernelIdentitySyncState
{
    /// <summary>
    /// Authentication failures in a row from which a feed counts as persistently rejected: three polls (45 s at the default
    /// <c>OrganizationGrantSync:PollInterval</c> of 15 s). A token is refreshed long before it expires, so even one 401 is
    /// unusual; three rule out a single request racing a kernel restart.
    /// </summary>
    public const int PersistentAuthFailureThreshold = 3;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, KernelIdentitySyncFeedSnapshot> _feeds = new(StringComparer.Ordinal);

    /// <summary>Every feed that has made a request, ordered by name.</summary>
    public IReadOnlyList<KernelIdentitySyncFeedSnapshot> Feeds
    {
        get
        {
            lock (_gate) return [.. _feeds.Values.OrderBy(f => f.Feed, StringComparer.Ordinal)];
        }
    }

    /// <summary>Records one request of <paramref name="feed"/>; returns the feed's state before and after it.</summary>
    public (KernelIdentitySyncFeedSnapshot? Previous, KernelIdentitySyncFeedSnapshot Current) Record(
        string feed, KernelIdentitySyncOutcome outcome, DateTimeOffset at, string? error = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(feed);

        lock (_gate)
        {
            _feeds.TryGetValue(feed, out var previous);
            var failures = outcome switch
            {
                KernelIdentitySyncOutcome.Synced => 0,
                KernelIdentitySyncOutcome.Unauthorized or KernelIdentitySyncOutcome.Forbidden or KernelIdentitySyncOutcome.TokenUnavailable
                    => (previous?.ConsecutiveAuthFailures ?? 0) + 1,
                _ => previous?.ConsecutiveAuthFailures ?? 0,
            };
            var current = new KernelIdentitySyncFeedSnapshot(
                feed, outcome, failures, at, outcome == KernelIdentitySyncOutcome.Synced ? null : error);
            _feeds[feed] = current;
            return (previous, current);
        }
    }
}
