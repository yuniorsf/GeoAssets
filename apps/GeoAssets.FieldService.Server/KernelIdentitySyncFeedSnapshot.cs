namespace GeoAssets.FieldService.Server;

/// <summary>
/// Where one kernel identity sync feed stands (XD01-560): its last request's <paramref name="LastOutcome"/> at
/// <paramref name="At"/>, the authentication failures in a row up to it, and the last failure's description.
/// </summary>
internal sealed record KernelIdentitySyncFeedSnapshot(
    string Feed,
    KernelIdentitySyncOutcome LastOutcome,
    int ConsecutiveAuthFailures,
    DateTimeOffset At,
    string? LastError)
{
    /// <summary>Whether the kernel has refused this host's credentials <see cref="KernelIdentitySyncState.PersistentAuthFailureThreshold"/> times in a row.</summary>
    public bool IsPersistentlyRejected => ConsecutiveAuthFailures >= KernelIdentitySyncState.PersistentAuthFailureThreshold;
}
