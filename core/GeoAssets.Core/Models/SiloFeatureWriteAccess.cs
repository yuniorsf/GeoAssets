namespace GeoAssets.Core.Models;

/// <summary>
/// What the caller may write on a distributor silo (XD01-493): <c>GET /api/geoassets/features/write-access</c>, the same
/// decision the silo's feature writes take — so a client offers editing exactly where the silo will accept it.
/// </summary>
/// <param name="Edit">Creating and updating features (<c>features:edit</c>).</param>
/// <param name="Delete">Deleting features (<c>features:delete</c>).</param>
public sealed record SiloFeatureWriteAccess(FeatureWriteAccess Edit, FeatureWriteAccess Delete)
{
    /// <summary>Nothing may be written.</summary>
    public static SiloFeatureWriteAccess None { get; } = new(FeatureWriteAccess.None, FeatureWriteAccess.None);
}
