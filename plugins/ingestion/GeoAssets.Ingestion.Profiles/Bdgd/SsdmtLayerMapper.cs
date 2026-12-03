using GeoAssets.Ingestion.Profiles.Electric;
using GeoAssets.Ingestion.Sources;

namespace GeoAssets.Ingestion.Profiles.Bdgd;

/// <summary>XD01-455: <c>SSDMT</c>: MV segments, <c>Start</c>/<c>End</c> by structure and node.</summary>
internal sealed class SsdmtLayerMapper : ILayerMapper
{
    public MappingResult Map(RawRecord record, string scope) =>
        BdgdSegments.Map(record, scope, BdgdFields.LayerSsdmt, ElectricAssetClasses.MvSegment);
}
