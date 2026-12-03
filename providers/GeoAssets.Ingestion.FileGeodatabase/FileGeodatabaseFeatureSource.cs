using System.Runtime.CompilerServices;
using GeoAssets.Ingestion.Profiles;
using GeoAssets.Ingestion.Sources;
using OSGeo.OGR;
using OSGeo.OSR;
using OgrLayer = OSGeo.OGR.Layer;

namespace GeoAssets.Ingestion.FileGeodatabase;

/// <summary>
/// XD01-455: streams a File Geodatabase layer's records (see <see cref="GdbRecordReader"/>): one read-only datasource
/// per <see cref="ReadAsync"/>, features read one at a time (<c>GetNextFeature</c>), geometries reprojected from the
/// layer's own CRS to the file set's working <see cref="LayerFileSet.CrsWkt"/> (kept native without one), and the
/// file set's <see cref="LayerFileSet.Joins"/> applied from tables loaded once per source and container.
/// </summary>
public sealed class FileGeodatabaseFeatureSource : IFeatureSource
{
    private readonly JoinTableCache _joins = new();

    public async IAsyncEnumerable<RawRecord> ReadAsync(LayerFileSet layer, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(layer);
        if (layer.GeometryPath is null)
            yield break;

        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        using var gdb = GdbDataSource.OpenReadOnly(layer.GeometryPath);
        var layerName = layer.SourceLayer ?? layer.Layer;
        using var source = gdb.FindLayer(layerName)
            ?? throw new InvalidDataException($"The File Geodatabase '{gdb.Path}' has no layer '{layerName}'.");
        using var toWorking = ToWorking(source, layer.CrsWkt);
        using var definition = source.GetLayerDefn();
        var joins = new List<(TableJoin, IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>)>(layer.Joins.Count);
        foreach (var join in layer.Joins)
            joins.Add((join, _joins.Load(gdb, join)));

        var reader = new GdbRecordReader(layer, definition, toWorking, joins);
        source.ResetReading();
        Feature? next;
        while ((next = source.GetNextFeature()) is not null)
        {
            using var feature = next;
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.Read(feature) is { } record)
                yield return record;
        }
    }

    private static CoordinateTransformation? ToWorking(OgrLayer layer, string? workingWkt)
    {
        if (string.IsNullOrWhiteSpace(workingWkt))
            return null;

        using var reference = layer.GetSpatialRef()
            ?? throw new InvalidDataException($"The layer '{layer.GetName()}' has no coordinate reference system to transform from.");
        return OgrTransformations.ToWorking(reference, workingWkt);
    }
}
