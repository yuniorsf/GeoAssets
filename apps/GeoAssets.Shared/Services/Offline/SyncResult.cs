namespace GeoAssets.Shared.Services.Offline;

/// <summary>Outcome of one <see cref="MauiSyncGateway.SyncAsync"/> run.</summary>
public sealed record SyncResult(
    int Pushed, int Pulled, int Reconciled, int Failed, IReadOnlyList<string> Errors, int ActionsApplied = 0, int ActionsFailed = 0,
    int PhotosUploaded = 0, int PhotosFailed = 0);
