using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Messaging.Events;

namespace GeoAssets.Provider.PostgreSQL.Repositories;

/// <summary>
/// The PostgreSQL <see cref="ISharedMutationBatchApplier"/> (XD01-507): <see cref="PostgresAssetMutationBatchApplier.ApplySharedAsync"/>
/// applies the batch to the shared catalog in one transaction, then <see cref="PostgresOrganizationAssetCatalogs.RefreshSharedAsync"/>
/// re-reads only the batch's features into the shared catalog's cache — the counterpart of
/// <see cref="OrganizationCatalogRefreshingApplier"/>, which reloads an organization's. A batch replayed after it was applied
/// writes nothing, and the refresh changes nothing.
///
/// A failed refresh fails the call after the batch committed; whoever sent the batch retries, the applier finds it already
/// applied and the refresh runs again.
/// </summary>
public sealed class SharedCatalogRefreshingApplier(
    PostgresAssetMutationBatchApplier inner, PostgresOrganizationAssetCatalogs catalogs) : ISharedMutationBatchApplier
{
    private readonly PostgresAssetMutationBatchApplier _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly PostgresOrganizationAssetCatalogs _catalogs = catalogs ?? throw new ArgumentNullException(nameof(catalogs));

    public async Task<AssetBatchAppliedEvent> ApplySharedAsync(AssetMutationBatchRequestedEvent batch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);

        var applied = await _inner.ApplySharedAsync(batch, ct).ConfigureAwait(false);
        await _catalogs.RefreshSharedAsync([.. batch.Mutations.Select(m => m.FeatureId)], ct).ConfigureAwait(false);
        return applied;
    }
}
