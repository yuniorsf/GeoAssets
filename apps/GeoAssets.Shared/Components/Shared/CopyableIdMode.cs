namespace GeoAssets.Shared.Components.Shared;

/// <summary>How <see cref="CopyableIdBadge"/> shows the identifier it copies.</summary>
public enum CopyableIdMode
{
    /// <summary>A short prefix of the identifier (<c>#a1b2c3d4</c>) beside the copy icon.</summary>
    Compact,

    /// <summary>The copy icon alone; the identifier is only in the tooltip and the clipboard.</summary>
    IconOnly,
}
