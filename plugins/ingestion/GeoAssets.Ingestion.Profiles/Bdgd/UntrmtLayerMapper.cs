using GeoAssets.Ingestion.Model;
using GeoAssets.Ingestion.Profiles.Electric;
using GeoAssets.Ingestion.Sources;

namespace GeoAssets.Ingestion.Profiles.Bdgd;

/// <summary>
/// XD01-455: <c>UNTRMT</c>: MV/LV transformers keyed (<c>UNTRMT</c>, <c>COD_ID</c>), mounted on their PONNOT, a branch
/// from the MV node <c>PAC_1</c> (<c>Start</c>) to the LV node <c>PAC_2</c> (<c>End</c>), plus a <c>Connection</c> to
/// <c>PAC_3</c> when set.
/// </summary>
internal sealed class UntrmtLayerMapper : ILayerMapper
{
    public MappingResult Map(RawRecord record, string scope) =>
        BdgdDevices.Map(
            record, scope, BdgdFields.LayerUntrmt, ElectricAssetClasses.Transformer,
            (BdgdFields.Node1, ReferenceRole.Start), (BdgdFields.Node2, ReferenceRole.End), (BdgdFields.Node3, ReferenceRole.Connection));
}
