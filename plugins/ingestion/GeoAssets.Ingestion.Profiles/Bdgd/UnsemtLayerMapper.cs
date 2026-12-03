using GeoAssets.Ingestion.Profiles.Common;
using GeoAssets.Ingestion.Profiles.Electric;
using GeoAssets.Ingestion.Sources;

namespace GeoAssets.Ingestion.Profiles.Bdgd;

/// <summary>
/// XD01-455: <c>UNSEMT</c>: MV switching units — <c>TIP_UNID</c> 29, 30 and 53 are breakers, 32 a recloser, anything
/// else a switch — mounted on the PONNOT under them, each a branch from node <c>PAC_1</c> to node <c>PAC_2</c>.
/// </summary>
internal sealed class UnsemtLayerMapper : ILayerMapper
{
    public MappingResult Map(RawRecord record, string scope) =>
        BdgdDevices.MapBranch(record, scope, BdgdFields.LayerUnsemt, Classify(record.Attributes));

    private static string Classify(IReadOnlyDictionary<string, object?> attributes) => SourceValues.Key(attributes, BdgdFields.UnitType) switch
    {
        "29" or "30" or "53" => ElectricAssetClasses.Breaker,
        "32" => ElectricAssetClasses.Recloser,
        _ => ElectricAssetClasses.Switch,
    };
}
