namespace GeoAssets.Shared.Services.LayerScope;

/// <summary>
/// Whether an attribute a Project's label, classification or rotation reads is in a MapLibre map's vector tiles (XD01-512,
/// <see cref="MapLibreTileProperties.AvailabilityOf"/>).
/// </summary>
public enum TileAttributeAvailability
{
    /// <summary>Always in the tiles: a layer rule of its asset type reads it, or it is a property every feature carries (<c>name</c>).</summary>
    InTiles = 0,

    /// <summary>Not read by a rule, so the map asks the tiles for it (<c>?props=</c>).</summary>
    AddedToTiles = 1,

    /// <summary>Past the most the tiles carry for its tenant (or not a valid key): only the GeoJSON overlay features have it.</summary>
    OverlayOnly = 2,
}
