using GeoAssets.Ingestion.Profiles;
using GeoAssets.Ingestion.Sources;
using NetTopologySuite;
using NetTopologySuite.Geometries;
using NetTopologySuite.IO;
using OSGeo.OGR;
using OSGeo.OSR;
using NtsGeometry = NetTopologySuite.Geometries.Geometry;

namespace GeoAssets.Ingestion.FileGeodatabase;

/// <summary>
/// XD01-455: turns the OGR features of one layer into <see cref="RawRecord"/>s: the geometry flattened to 2D,
/// transformed to the working CRS (when there is one) and read as NTS (SRID 0); every field as its raw value
/// (<see cref="OgrAttributeValues"/>), plus each joined table's fields as <c>{Table}.{Field}</c> (null without a match);
/// the record number is the FID. A feature without geometry yields no record.
/// </summary>
internal sealed class GdbRecordReader
{
    private readonly LayerFileSet _layer;
    private readonly CoordinateTransformation? _toWorking;
    private readonly string[] _fieldNames;
    private readonly ActiveJoin[] _joins;
    private readonly int _attributeCount;
    private readonly WKBReader _wkb = new(new NtsGeometryServices(PrecisionModel.Floating.Value, 0));
    private byte[] _buffer = new byte[1024];

    public GdbRecordReader(
        LayerFileSet layer,
        FeatureDefn definition,
        CoordinateTransformation? toWorking,
        IReadOnlyList<(TableJoin Join, IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> Rows)> joins)
    {
        ArgumentNullException.ThrowIfNull(definition);
        _layer = layer;
        _toWorking = toWorking;
        _fieldNames = new string[definition.GetFieldCount()];
        for (var i = 0; i < _fieldNames.Length; i++)
        {
            using var field = definition.GetFieldDefn(i);
            _fieldNames[i] = field.GetName();
        }

        _joins = [.. joins.Select(entry => new ActiveJoin(
            OgrAttributeValues.FieldIndex(definition, entry.Join.LocalField),
            entry.Rows,
            [.. entry.Join.Fields],
            [.. entry.Join.Fields.Select(field => string.Concat(entry.Join.Table, ".", field))]))];
        _attributeCount = _fieldNames.Length + _joins.Sum(join => join.Fields.Length);
    }

    public RawRecord? Read(Feature feature)
    {
        ArgumentNullException.ThrowIfNull(feature);
        var geometry = ReadGeometry(feature);
        return geometry is null ? null : new RawRecord(_layer, feature.GetFID(), geometry, ReadAttributes(feature));
    }

    private NtsGeometry? ReadGeometry(Feature feature)
    {
        using var geometry = feature.GetGeometryRef();
        if (geometry is null || geometry.IsEmpty())
            return null;

        geometry.FlattenTo2D();
        if (_toWorking is not null && geometry.Transform(_toWorking) != 0)
            throw new InvalidDataException($"{_layer.Layer} feature {feature.GetFID()} cannot be transformed to the working CRS.");

        var size = geometry.WkbSize();
        if (_buffer.Length < size)
            _buffer = new byte[Math.Max(size, _buffer.Length * 2)];
        _ = geometry.ExportToWkb(_buffer, wkbByteOrder.wkbNDR);
        var nts = _wkb.Read(_buffer);
        return nts.IsEmpty ? null : nts;
    }

    private Dictionary<string, object?> ReadAttributes(Feature feature)
    {
        var attributes = new Dictionary<string, object?>(_attributeCount, StringComparer.Ordinal);
        for (var i = 0; i < _fieldNames.Length; i++)
            attributes[_fieldNames[i]] = OgrAttributeValues.Read(feature, i);

        foreach (var join in _joins)
        {
            var key = join.LocalIndex < 0 ? null : JoinTableCache.KeyText(OgrAttributeValues.Read(feature, join.LocalIndex));
            var row = key is null ? null : join.Rows.GetValueOrDefault(key);
            for (var i = 0; i < join.Fields.Length; i++)
                attributes[join.AttributeNames[i]] = row?.GetValueOrDefault(join.Fields[i]);
        }

        return attributes;
    }

    private sealed record ActiveJoin(
        int LocalIndex,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> Rows,
        string[] Fields,
        string[] AttributeNames);
}
