namespace GeoAssets.Ingestion.Sources;

/// <summary>XD01-455: the container format of a profile's deliveries, which picks the inventory and source adapters.</summary>
public enum DeliveryFormat
{
    /// <summary>Folders of Shapefiles, one folder per region.</summary>
    Shapefile = 0,

    /// <summary>One Esri File Geodatabase (<c>.gdb</c> folder) holding every layer.</summary>
    FileGeodatabase = 1,
}
