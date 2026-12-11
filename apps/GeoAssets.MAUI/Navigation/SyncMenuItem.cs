using GeoAssets.Core.Navigation;
using GeoAssets.Shared.Components.Offline;

namespace GeoAssets.MAUI.Navigation;

/// <summary>
/// XD01-644: "Sync" in the left nav — <see cref="SyncStatusPanel"/>: "Sync now", the last successful sync and the
/// outbox's pending and failed entries. MAUI only: only this app keeps an offline outbox.
/// </summary>
internal sealed class SyncMenuItem : MenuPanelItem
{
    public override string Id => "offline-sync";
    public override string LabelKey => "sync.title";
    public override string? Icon => "🔄";
    public override int SortOrder => 57;
    public override Type ComponentType => typeof(SyncStatusPanel);
}
