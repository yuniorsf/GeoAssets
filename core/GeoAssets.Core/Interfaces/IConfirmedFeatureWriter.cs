using GeoAssets.Core.Models;

namespace GeoAssets.Core.Interfaces;

/// <summary>
/// Feature writes a provider confirms with its server (XD01-494): each is applied to the local copy at once, sent, and
/// rolled back — the provider's own feature events raised again — when the server doesn't accept it; the answer says how
/// it ended. A write the provider makes on its own (its synchronous <see cref="IAssetProvider"/> writes) that the server
/// rejects is reported through <see cref="WriteRejected"/>.
/// </summary>
public interface IConfirmedFeatureWriter
{
    /// <summary>Creates <paramref name="feature"/>.</summary>
    Task<FeatureWriteResult> AddAsync(GeoFeature feature, CancellationToken ct = default);

    /// <summary>Replaces the feature of <paramref name="feature"/>'s id.</summary>
    Task<FeatureWriteResult> UpdateAsync(GeoFeature feature, CancellationToken ct = default);

    /// <summary>Deletes the feature <paramref name="id"/>.</summary>
    Task<FeatureWriteResult> DeleteAsync(string id, CancellationToken ct = default);

    /// <summary>Raised after a write the server didn't accept has been rolled back.</summary>
    event EventHandler<FeatureWriteRejectedEventArgs>? WriteRejected;
}
