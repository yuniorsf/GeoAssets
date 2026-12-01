namespace GeoAssets.Core.Rendering;

/// <summary>Why a vector tile's <c>props</c> parameter was refused (XD01-512, <see cref="TileRequestedProperties.TryParse"/>).</summary>
public enum TilePropertyRequestError
{
    /// <summary>Accepted.</summary>
    None = 0,

    /// <summary>A key breaks <see cref="TileRequestedProperties.IsValidKey"/> (an empty item included).</summary>
    InvalidKey = 1,

    /// <summary>More distinct, non-reserved keys than the server's maximum.</summary>
    TooMany = 2,
}
