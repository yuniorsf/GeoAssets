namespace GeoAssets.Provider.PostgreSQL.Repositories;

/// <summary>
/// The kernel replicas' feature write announcements (XD01-508), as one replica hears them: <see cref="PostgresFeatureWriteFeed"/>
/// over the GeoAssets database's <c>LISTEN</c>/<c>NOTIFY</c>.
/// </summary>
public interface IFeatureWriteFeed
{
    /// <summary>
    /// Subscribes, calls <paramref name="subscribed"/> once the subscription is in place (announcements sent from then on
    /// are heard; those sent before it never are), then hands every announcement to <paramref name="written"/>, in order,
    /// until <paramref name="ct"/> is cancelled or the subscription fails — never returns otherwise. A failure of either
    /// callback ends the subscription with it.
    /// </summary>
    Task ListenAsync(
        Func<CancellationToken, Task> subscribed, Func<FeatureWriteAnnouncement, CancellationToken, Task> written, CancellationToken ct);
}
