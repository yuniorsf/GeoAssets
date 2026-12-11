namespace GeoAssets.Shared.Services.Offline;

/// <summary>
/// XD01-651: the device's queue of <see cref="LocalFieldWorkAction"/>s, in the order they were made. An action leaves
/// the queue when the server applied it (or answered it as already applied); a refused one stays, with its attempts and
/// the server's reason, for the next sync and the Sync panel.
/// </summary>
public interface ILocalFieldWorkActionQueue
{
    Task<long> NextSequenceNumberAsync(CancellationToken ct = default);

    Task EnqueueAsync(LocalFieldWorkAction action, CancellationToken ct = default);

    /// <summary>Every action not yet applied, by <see cref="LocalFieldWorkAction.SequenceNumber"/>.</summary>
    Task<IReadOnlyList<LocalFieldWorkAction>> GetPendingInOrderAsync(CancellationToken ct = default);

    Task MarkAppliedAsync(Guid actionId, CancellationToken ct = default);

    Task MarkFailedAsync(Guid actionId, string error, CancellationToken ct = default);
}
