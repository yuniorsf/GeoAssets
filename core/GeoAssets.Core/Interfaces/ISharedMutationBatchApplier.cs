using GeoAssets.Core.Messaging.Events;

namespace GeoAssets.Core.Interfaces;

/// <summary>
/// Applies a mutation batch to the shared catalog — the features no organization owns — whole or not at all (XD01-507):
/// every mutation and the batch's idempotency record in one transaction, then the host's cached copy of the batch's
/// features brought up to date. The counterpart of <see cref="IAssetMutationBatchApplier"/>, which applies an
/// organization's batch and refuses one naming none; a host registers it only when its store can do both.
/// </summary>
public interface ISharedMutationBatchApplier
{
    /// <summary>Applies <paramref name="batch"/> to the shared catalog, whatever organization it names.</summary>
    Task<AssetBatchAppliedEvent> ApplySharedAsync(AssetMutationBatchRequestedEvent batch, CancellationToken ct);
}
