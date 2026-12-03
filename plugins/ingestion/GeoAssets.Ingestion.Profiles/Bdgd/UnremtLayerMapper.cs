using GeoAssets.Ingestion.Profiles.Electric;
using GeoAssets.Ingestion.Sources;

namespace GeoAssets.Ingestion.Profiles.Bdgd;

/// <summary>XD01-455: <c>UNREMT</c>: MV voltage regulators, a branch from node <c>PAC_1</c> to node <c>PAC_2</c>.</summary>
internal sealed class UnremtLayerMapper : ILayerMapper
{
    public MappingResult Map(RawRecord record, string scope) =>
        BdgdDevices.MapBranch(record, scope, BdgdFields.LayerUnremt, ElectricAssetClasses.VoltageRegulator);
}
