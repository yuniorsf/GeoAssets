using GeoAssets.Shared.Services.Offline;
using Microsoft.Maui.Networking;

namespace GeoAssets.MAUI.Services.Offline;

/// <summary>
/// Triggers <see cref="MauiSyncGateway.SyncAsync"/> automatically when the device regains
/// internet access (XD01-276's AC: "connectivity-aware outbox flush on reconnect") — subscribes
/// to <see cref="Connectivity.ConnectivityChanged"/> and fires only on the transition <em>into</em>
/// <see cref="NetworkAccess.Internet"/>, not on every connectivity event while already online
/// (e.g. a Wi-Fi/cellular handoff that never drops internet access), so a flush isn't attempted
/// redundantly.
///
/// It syncs through <see cref="OfflineSyncCoordinator"/> (XD01-644), like start-up and "Sync now", so a reconnect
/// during another sync joins it instead of running a second one. A failure is recorded and logged by the coordinator —
/// the outbox entries stay pending for the next sync, same "no partial, no silent retry storm" posture
/// <see cref="MauiSyncGateway"/> itself already documents.
/// </summary>
internal sealed class ConnectivitySyncTrigger(OfflineSyncCoordinator coordinator) : IDisposable
{
    private NetworkAccess _lastAccess = Connectivity.Current.NetworkAccess;

    /// <summary>Call once at app startup. Idempotent to call more than once (re-subscribing would double-fire, so don't).</summary>
    public void Start() => Connectivity.Current.ConnectivityChanged += OnConnectivityChanged;

    public void Dispose() => Connectivity.Current.ConnectivityChanged -= OnConnectivityChanged;

    private void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs e)
    {
        var previousAccess = _lastAccess;
        _lastAccess = e.NetworkAccess;

        if (previousAccess == NetworkAccess.Internet || e.NetworkAccess != NetworkAccess.Internet)
            return;

        _ = coordinator.SyncAsync(OfflineSyncReason.Reconnected);
    }
}
