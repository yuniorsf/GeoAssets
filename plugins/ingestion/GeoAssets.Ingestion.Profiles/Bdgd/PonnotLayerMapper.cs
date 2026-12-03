using GeoAssets.Ingestion.Model;
using GeoAssets.Ingestion.Profiles.Common;
using GeoAssets.Ingestion.Profiles.Electric;
using GeoAssets.Ingestion.Sources;

namespace GeoAssets.Ingestion.Profiles.Bdgd;

/// <summary>
/// XD01-455: <c>PONNOT</c>: structures keyed (<c>PONNOT</c>, <c>COD_ID</c>); <c>TIP_PN</c> <c>POS</c> is a pole,
/// <c>TOR</c> a tower, anything else (and a geometry-only record) a geographic point. No references.
/// </summary>
internal sealed class PonnotLayerMapper : ILayerMapper
{
    public MappingResult Map(RawRecord record, string scope)
    {
        ArgumentNullException.ThrowIfNull(record);
        var key = BdgdElements.Key(record, BdgdFields.LayerPonnot);
        return MappingResult.Mapped(BdgdElements.Create(record, scope, key, ElementKind.Structure, Classify(record), []));
    }

    private static string Classify(RawRecord record) => SourceValues.Text(record.Attributes, BdgdFields.StructureType) switch
    {
        "POS" => ElectricAssetClasses.Pole,
        "TOR" => ElectricAssetClasses.Tower,
        _ => ElectricAssetClasses.GeographicPoint,
    };
}
