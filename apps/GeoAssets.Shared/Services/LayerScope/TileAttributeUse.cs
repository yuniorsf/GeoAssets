namespace GeoAssets.Shared.Services.LayerScope;

/// <summary>An attribute a Project reads from the features of one asset type (XD01-512): a label's, a classification's or a rotation's.</summary>
/// <param name="AssetTypeId">The asset type whose features it is read from.</param>
/// <param name="Key">The attribute.</param>
public readonly record struct TileAttributeUse(Guid AssetTypeId, string Key);
