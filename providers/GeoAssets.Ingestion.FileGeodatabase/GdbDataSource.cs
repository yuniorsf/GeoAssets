using GeoAssets.Provider.Gdal;
using OSGeo.OGR;
using OgrLayer = OSGeo.OGR.Layer;

namespace GeoAssets.Ingestion.FileGeodatabase;

/// <summary>
/// XD01-455: a File Geodatabase opened read-only with OGR's <c>OpenFileGDB</c> driver (GDAL configured through
/// <see cref="GdalNativeInitializer"/>), and its layers and tables looked up by name, ignoring case.
/// </summary>
internal sealed class GdbDataSource : IDisposable
{
    private const string DriverName = "OpenFileGDB";

    private readonly DataSource _dataSource;

    private GdbDataSource(string path, DataSource dataSource)
    {
        Path = path;
        _dataSource = dataSource;
    }

    public string Path { get; }

    /// <exception cref="InvalidDataException">The path is not a File Geodatabase GDAL can read.</exception>
    public static GdbDataSource OpenReadOnly(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        GdalNativeInitializer.EnsureInitialized();
        using var driver = Ogr.GetDriverByName(DriverName)
            ?? throw new InvalidDataException($"GDAL {GdalNativeInitializer.NativeVersion} was built without its '{DriverName}' driver.");
        try
        {
            var dataSource = driver.Open(path, 0)
                ?? throw new InvalidDataException($"'{path}' is not a readable File Geodatabase: {OSGeo.GDAL.Gdal.GetLastErrorMsg()}");
            return new GdbDataSource(path, dataSource);
        }
        catch (ApplicationException exception)
        {
            throw new InvalidDataException($"'{path}' is not a readable File Geodatabase: {exception.Message}", exception);
        }
    }

    /// <summary>The layer or table named <paramref name="name"/> (ignoring case), else <c>null</c>.</summary>
    public OgrLayer? FindLayer(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        for (var i = 0; i < _dataSource.GetLayerCount(); i++)
        {
            string layerName;
            using (var candidate = _dataSource.GetLayerByIndex(i))
                layerName = candidate.GetName();
            if (string.Equals(layerName, name, StringComparison.OrdinalIgnoreCase))
                return _dataSource.GetLayerByName(layerName);
        }

        return null;
    }

    public void Dispose() => _dataSource.Dispose();
}
