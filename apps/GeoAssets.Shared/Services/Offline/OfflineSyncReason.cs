namespace GeoAssets.Shared.Services.Offline;

/// <summary>XD01-644: what asked for an offline sync.</summary>
public enum OfflineSyncReason
{
    /// <summary>Once after the user is signed in at start-up.</summary>
    Startup,

    /// <summary>The device regained internet access.</summary>
    Reconnected,

    /// <summary>The technician's "Sync now".</summary>
    OnDemand,
}
