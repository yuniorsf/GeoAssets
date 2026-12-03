using GeoAssets.Ingestion.Model;
using GeoAssets.Ingestion.Profiles.Common;
using GeoAssets.Ingestion.Profiles.Electric;
using GeoAssets.Ingestion.Sources;

namespace GeoAssets.Ingestion.Profiles.Bdgd;

/// <summary>
/// XD01-455: <c>SSDBT</c>: LV segments, <c>Start</c>/<c>End</c> (no node keys on the <c>_C</c> connection branches),
/// fed by their transformer (<c>FedBy</c> <c>UNTRMT</c> <c>UNI_TR_MT</c>, when set).
/// </summary>
internal sealed class SsdbtLayerMapper : ILayerMapper
{
    public MappingResult Map(RawRecord record, string scope) =>
        BdgdSegments.Map(
            record, scope, BdgdFields.LayerSsdbt, ElectricAssetClasses.LvSegment, syntheticNodes: true,
            extraReferences: FedBy);

    private static IEnumerable<ElementReference> FedBy(IReadOnlyDictionary<string, object?> attributes)
    {
        if (SourceValues.Key(attributes, BdgdFields.Transformer) is { } transformer)
            yield return new ElementReference(ReferenceRole.FedBy, BdgdFields.NamespaceUntrmt, transformer);
    }
}
