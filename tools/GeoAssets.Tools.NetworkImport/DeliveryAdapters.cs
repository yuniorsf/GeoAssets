using GeoAssets.Ingestion.FileGeodatabase;
using GeoAssets.Ingestion.Profiles;
using GeoAssets.Ingestion.Shapefile;
using GeoAssets.Ingestion.Sources;

namespace GeoAssets.Tools.NetworkImport;

/// <summary>XD01-455: the inventory and source adapters of a profile's <see cref="ISourceProfile.Format"/>.</summary>
internal static class DeliveryAdapters
{
    internal static (ISourceInventory Inventory, IFeatureSource Source) For(ISourceProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return profile.Format switch
        {
            DeliveryFormat.Shapefile => (new ShapefileDeliveryInventory(), new ShapefileFeatureSource()),
            DeliveryFormat.FileGeodatabase => (new FileGeodatabaseDeliveryInventory(), new FileGeodatabaseFeatureSource()),
            _ => throw new ArgumentOutOfRangeException(nameof(profile), profile.Format, "Unknown delivery format."),
        };
    }
}
