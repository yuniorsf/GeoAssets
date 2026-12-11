namespace GeoAssets.Shared.Services.Offline;

/// <summary>
/// XD01-644: one finished run of <see cref="OfflineSyncCoordinator"/> — the gateway's <paramref name="Result"/>, or the
/// <paramref name="Error"/> that stopped it (e.g. the server unreachable).
/// </summary>
public sealed record OfflineSyncRun(
    OfflineSyncReason Reason, DateTimeOffset StartedAt, DateTimeOffset FinishedAt, SyncResult? Result, string? Error)
{
    /// <summary>Whether the run got through (single entries may still have failed: <see cref="SyncResult.Failed"/>).</summary>
    public bool Succeeded => Error is null;
}
