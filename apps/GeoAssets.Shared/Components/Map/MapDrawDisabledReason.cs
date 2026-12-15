namespace GeoAssets.Shared.Components.Map;

/// <summary>Why the map tool bar's Draw is disabled on the active entry (XD01-687).</summary>
public enum MapDrawDisabledReason
{
    /// <summary>The entry draws no editable features (WMS, WFS, a tile pack…).</summary>
    ReadOnlyEntry,

    /// <summary>A distributor silo the caller has no write access to (XD01-495).</summary>
    NoWriteAccess,

    /// <summary>The caller lacks <c>features:edit</c>.</summary>
    NoPermission
}
