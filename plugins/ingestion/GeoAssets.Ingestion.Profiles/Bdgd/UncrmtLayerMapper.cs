using GeoAssets.Ingestion.Model;
using GeoAssets.Ingestion.Profiles.Electric;
using GeoAssets.Ingestion.Sources;

namespace GeoAssets.Ingestion.Profiles.Bdgd;

/// <summary>XD01-455: <c>UNCRMT</c>: MV capacitor banks, mounted on their PONNOT and connected to node <c>PAC_1</c>.</summary>
internal sealed class UncrmtLayerMapper : ILayerMapper
{
    public MappingResult Map(RawRecord record, string scope) =>
        BdgdDevices.Map(record, scope, BdgdFields.LayerUncrmt, ElectricAssetClasses.CapacitorBank, (BdgdFields.Node1, ReferenceRole.Connection));
}
