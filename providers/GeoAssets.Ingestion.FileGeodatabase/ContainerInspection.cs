using GeoAssets.Ingestion.Model;
using GeoAssets.Ingestion.Profiles;
using GeoAssets.Ingestion.Sources;
using OSGeo.OGR;
using NtsEnvelope = NetTopologySuite.Geometries.Envelope;
using OgrLayer = OSGeo.OGR.Layer;

namespace GeoAssets.Ingestion.FileGeodatabase;

/// <summary>XD01-455: checks the profile's layers in one opened File Geodatabase (see <see cref="FileGeodatabaseDeliveryInventory"/>).</summary>
internal sealed class ContainerInspection(GdbDataSource gdb, ISourceProfile profile, CancellationToken cancellationToken)
{
    private const double AreaMarginDegrees = 0.1;

    private static readonly NtsEnvelope LonLatRange = new(-180, 180, -90, 90);
    private static readonly NtsEnvelope BrazilExtent = new(-74.1, -28.5, -34.0, 5.4);

    private readonly List<ImportIssue> _issues = [];
    private readonly HashSet<string> _reportedMissing = new(StringComparer.OrdinalIgnoreCase);

    public DeliveryInventory Inspect()
    {
        var found = new List<(LayerDefinition Definition, OgrLayer Layer, NtsEnvelope? Extent)>();
        try
        {
            foreach (var definition in profile.Layers)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (gdb.FindLayer(definition.FileStem) is { } layer)
                    found.Add((definition, layer, OgrTransformations.GeographicExtent(layer)));
                else
                    Missing(definition.FileStem, $"The {definition.Name} layer is not in the File Geodatabase.");
            }

            var area = AreaExtent();
            var workingWkt = WorkingCrs(found.Select(entry => entry.Extent));
            var layers = new List<LayerFileSet>(found.Count);
            foreach (var (definition, layer, extent) in found)
            {
                cancellationToken.ThrowIfCancellationRequested();
                layers.Add(InspectLayer(definition, layer, extent, area, workingWkt));
            }

            return new DeliveryInventory(gdb.Path, profile.Id, layers, _issues);
        }
        finally
        {
            foreach (var entry in found)
                entry.Layer.Dispose();
        }
    }

    private LayerFileSet InspectLayer(LayerDefinition definition, OgrLayer layer, NtsEnvelope? geographicExtent, NtsEnvelope area, string? workingWkt)
    {
        var name = layer.GetName();
        var fileSet = new LayerFileSet
        {
            Layer = definition.Name,
            Region = string.Empty,
            GeometryPath = gdb.Path,
            AttributeTablePath = gdb.Path,
            IndexPath = gdb.Path,
            SourceLayer = name,
            GeometryType = Ogr.GeometryTypeToName(layer.GetGeomType()),
            RecordCount = Math.Max(0, layer.GetFeatureCount(1)),
            Joins = Joins(definition),
        };

        if (layer.GetGeomType() == wkbGeometryType.wkbNone)
            return Unusable(fileSet, ImportIssueCodes.CorruptGeometry, name, "The layer has no geometry; it cannot be imported.");

        using var reference = layer.GetSpatialRef();
        if (reference is null)
            return Unusable(fileSet, ImportIssueCodes.UnsupportedCrs, name, "The layer has no coordinate reference system; it cannot be imported.");

        fileSet = fileSet with { SourceCrsWkt = OgrTransformations.Wkt(reference) };
        if (workingWkt is null)
            return fileSet with { Verdict = LayerVerdict.Unusable };

        using var toWorking = OgrTransformations.ToWorking(reference, workingWkt);
        var facts = GdbLayerProbe.Inspect(layer, toWorking, cancellationToken);
        fileSet = fileSet with { CrsWkt = workingWkt, RecordCount = facts.RecordCount, GeometryType = facts.GeometryType };

        var defect = (reference.IsGeographic() == 1 && facts.Extent is { } own ? GeometrySanity.FindAreaDefect(own, LonLatRange) : null)
            ?? (geographicExtent is { } extent ? GeometrySanity.FindAreaDefect(extent, area) : null)
            ?? GeometrySanity.FindSpreadDefect(facts.SampledShapes, facts.DistinctMetreX);
        return defect is null
            ? fileSet with { Verdict = LayerVerdict.Usable }
            : Unusable(fileSet, ImportIssueCodes.CorruptGeometry, name, $"Corrupt geometry: {defect}.");
    }

    private List<TableJoin> Joins(LayerDefinition definition)
    {
        var joins = new List<TableJoin>(definition.Joins.Count);
        foreach (var join in definition.Joins)
        {
            using var table = gdb.FindLayer(join.Table);
            if (table is null)
                Missing(join.Table, $"The {join.Table} table joined onto {definition.Name} is not in the File Geodatabase; its fields stay empty.");
            else
                joins.Add(join);
        }

        return joins;
    }

    /// <summary>The profile's area layer extent plus a margin, else Brazil's extent.</summary>
    private NtsEnvelope AreaExtent()
    {
        if (profile.AreaLayer is not { } areaLayer)
            return BrazilExtent;

        using var layer = gdb.FindLayer(areaLayer);
        if (layer is null)
        {
            Missing(areaLayer, $"The area layer {areaLayer} is not in the File Geodatabase; layer extents are checked against Brazil's instead.");
            return BrazilExtent;
        }

        if (OgrTransformations.GeographicExtent(layer) is not { } extent)
            return BrazilExtent;

        var area = new NtsEnvelope(extent);
        area.ExpandBy(AreaMarginDegrees);
        return area;
    }

    /// <summary>SIRGAS 2000 / UTM in the zone of the centre of the layers' (sane) union extent; <c>null</c>, reported, when there is none.</summary>
    private string? WorkingCrs(IEnumerable<NtsEnvelope?> extents)
    {
        var union = new NtsEnvelope();
        foreach (var extent in extents)
        {
            if (extent is not null && LonLatRange.Contains(extent))
                union.ExpandToInclude(extent);
        }

        if (union.IsNull)
        {
            Report(IssueSeverity.Error, ImportIssueCodes.UnsupportedCrs, gdb.Path, "No layer has a longitude/latitude extent to choose the working UTM zone from; no layer can be imported.");
            return null;
        }

        try
        {
            var centre = union.Centre;
            return WorkingProjection.WktFor(WorkingProjection.EpsgFor(centre.X, centre.Y));
        }
        catch (ArgumentOutOfRangeException exception)
        {
            Report(IssueSeverity.Error, ImportIssueCodes.UnsupportedCrs, gdb.Path, $"No working CRS for this delivery: {exception.Message} No layer can be imported.");
            return null;
        }
    }

    private LayerFileSet Unusable(LayerFileSet fileSet, string code, string subject, string message)
    {
        Report(IssueSeverity.Error, code, subject, message);
        return fileSet with { Verdict = LayerVerdict.Unusable };
    }

    private void Missing(string name, string message)
    {
        if (_reportedMissing.Add(name))
            Report(IssueSeverity.Warning, ImportIssueCodes.MissingLayer, name, message);
    }

    private void Report(IssueSeverity severity, string code, string subject, string message) =>
        _issues.Add(new ImportIssue(severity, code, subject, message));
}
