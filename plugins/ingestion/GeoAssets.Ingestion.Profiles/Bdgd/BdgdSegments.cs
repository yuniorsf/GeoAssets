using GeoAssets.Ingestion.Model;
using GeoAssets.Ingestion.Profiles.Common;
using GeoAssets.Ingestion.Sources;

namespace GeoAssets.Ingestion.Profiles.Bdgd;

/// <summary>
/// XD01-455: the mapping the three BDGD segment layers share: key (layer, <c>COD_ID</c>), <c>Start</c> → PONNOT
/// <c>PN_CON_1</c> on node <c>PAC_1</c> and <c>End</c> → PONNOT <c>PN_CON_2</c> on node <c>PAC_2</c>, each snapping
/// from the line's own end. With <paramref name="syntheticNodes"/> (LV) a segment whose <c>COD_ID</c> ends in
/// <c>_C</c> carries no node keys — its PACs are synthetic, only its <c>PN_CON</c> is trusted. Geometry-only records
/// keep the snap-only ends.
/// </summary>
internal static class BdgdSegments
{
    public static MappingResult Map(
        RawRecord record,
        string scope,
        string layer,
        string assetClass,
        bool syntheticNodes = false,
        Func<IReadOnlyDictionary<string, object?>, IEnumerable<ElementReference>>? extraReferences = null)
    {
        ArgumentNullException.ThrowIfNull(record);
        var key = BdgdElements.Key(record, layer);
        var start = SourceGeometry.Start(record.Geometry);
        var end = SourceGeometry.End(record.Geometry);
        if (BdgdElements.IsGeometryOnly(record))
        {
            ElementReference[] snapped =
            [
                new(ReferenceRole.Start, BdgdFields.NamespacePonnot, null, SnapPoint: start),
                new(ReferenceRole.End, BdgdFields.NamespacePonnot, null, SnapPoint: end),
            ];
            return MappingResult.Mapped(BdgdElements.Create(record, scope, key, ElementKind.Segment, assetClass, snapped));
        }

        var attributes = record.Attributes;
        var synthetic = syntheticNodes && BdgdElements.Id(record) is { } id && id.EndsWith(BdgdFields.SyntheticSuffix, StringComparison.Ordinal);
        var references = new List<ElementReference>
        {
            new(ReferenceRole.Start, BdgdFields.NamespacePonnot, SourceValues.Key(attributes, BdgdFields.StartStructure), SnapPoint: start,
                NodeKey: synthetic ? null : SourceValues.Key(attributes, BdgdFields.Node1)),
            new(ReferenceRole.End, BdgdFields.NamespacePonnot, SourceValues.Key(attributes, BdgdFields.EndStructure), SnapPoint: end,
                NodeKey: synthetic ? null : SourceValues.Key(attributes, BdgdFields.Node2)),
        };
        if (extraReferences is not null)
            references.AddRange(extraReferences(attributes));

        return MappingResult.Mapped(BdgdElements.Create(record, scope, key, ElementKind.Segment, assetClass, references));
    }
}
