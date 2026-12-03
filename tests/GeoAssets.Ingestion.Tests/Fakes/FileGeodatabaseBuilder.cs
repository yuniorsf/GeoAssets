using GeoAssets.Provider.Gdal;
using OSGeo.OGR;
using OSGeo.OSR;

namespace GeoAssets.Ingestion.Tests.Fakes;

/// <summary>Writes a small OpenFileGDB (EPSG:4674 layers, named like a BDGD delivery) into a temp folder; deleted on dispose.</summary>
internal sealed class FileGeodatabaseBuilder : IDisposable
{
    public const int SourceEpsg = 4674;

    private readonly List<(string Name, wkbGeometryType Type, IReadOnlyList<GdbField> Fields, IReadOnlyList<GdbRow> Rows)> _layers = [];
    private bool _built;

    public FileGeodatabaseBuilder(string name = "delivery.gdb")
    {
        Root = Path.Combine(Path.GetTempPath(), "bdgd-gdb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        GdbPath = Path.Combine(Root, name);
    }

    public string Root { get; }

    public string GdbPath { get; }

    public static GdbField Text(string name) => new(name, FieldType.OFTString);

    public static GdbField Integer(string name) => new(name, FieldType.OFTInteger);

    public static GdbField Long(string name) => new(name, FieldType.OFTInteger64);

    public static GdbField Real(string name) => new(name, FieldType.OFTReal);

    public static GdbField Date(string name) => new(name, FieldType.OFTDate);

    public FileGeodatabaseBuilder AddLayer(string name, wkbGeometryType type, IReadOnlyList<GdbField> fields, IReadOnlyList<GdbRow> rows)
    {
        _layers.Add((name, type, fields, rows));
        return this;
    }

    public FileGeodatabaseBuilder AddTable(string name, IReadOnlyList<GdbField> fields, IReadOnlyList<GdbRow> rows) =>
        AddLayer(name, wkbGeometryType.wkbNone, fields, rows);

    public string Build()
    {
        if (_built)
        {
            return GdbPath;
        }

        GdalNativeInitializer.EnsureInitialized();
        using var driver = Ogr.GetDriverByName("OpenFileGDB");
        using var srs = new SpatialReference(null);
        srs.ImportFromEPSG(SourceEpsg);
        srs.SetAxisMappingStrategy(AxisMappingStrategy.OAMS_TRADITIONAL_GIS_ORDER);
        using var dataSource = driver.CreateDataSource(GdbPath, []);
        foreach (var (name, type, fields, rows) in _layers)
        {
            WriteLayer(dataSource, srs, name, type, fields, rows);
        }

        _built = true;
        return GdbPath;
    }

    public void Dispose()
    {
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }

    private static void WriteLayer(DataSource dataSource, SpatialReference srs, string name, wkbGeometryType type, IReadOnlyList<GdbField> fields, IReadOnlyList<GdbRow> rows)
    {
        using var layer = dataSource.CreateLayer(name, type == wkbGeometryType.wkbNone ? null : srs, type, []);
        foreach (var field in fields)
        {
            using var definition = new FieldDefn(field.Name, field.Type);
            layer.CreateField(definition, 1);
        }

        using var layerDefinition = layer.GetLayerDefn();
        foreach (var row in rows)
        {
            using var feature = new Feature(layerDefinition);
            foreach (var field in fields)
            {
                SetValue(feature, layerDefinition.GetFieldIndex(field.Name), row.Values.GetValueOrDefault(field.Name));
            }

            if (row.Wkt is not null)
            {
                var wkt = row.Wkt;
                using var geometry = Ogr.CreateGeometryFromWkt(ref wkt, srs);
                feature.SetGeometry(geometry);
            }

            layer.CreateFeature(feature);
        }
    }

    private static void SetValue(Feature feature, int index, object? value)
    {
        switch (value)
        {
            case null:
                feature.SetFieldNull(index);
                break;
            case string text:
                feature.SetField(index, text);
                break;
            case int integer:
                feature.SetField(index, integer);
                break;
            case long big:
                feature.SetFieldInteger64(index, big);
                break;
            case double real:
                feature.SetField(index, real);
                break;
            case DateTime date:
                feature.SetField(index, date.Year, date.Month, date.Day, date.Hour, date.Minute, date.Second, 0);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(value), value, "Unsupported field value.");
        }
    }
}
