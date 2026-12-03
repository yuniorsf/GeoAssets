using GeoAssets.Ingestion.Model;
using GeoAssets.Ingestion.Profiles.Common;
using GeoAssets.Ingestion.Sources;

namespace GeoAssets.Ingestion.Profiles.Bdgd;

/// <summary>
/// XD01-455: the mapping the BDGD equipment layers share. Equipment has no <c>PN_CON</c>: it is <c>Location</c>-mounted on
/// the PONNOT it sits on (by snap from its point), and each of its terminals is a reference to an electrical node (a
/// <c>PAC_*</c> field, when set) — resolved to the structure carrying that node, else snapped from the device point.
/// Geometry-only records keep the snap-only location.
/// </summary>
internal static class BdgdDevices
{
    /// <summary>A two-terminal branch: <c>Start</c> on <c>PAC_1</c>, <c>End</c> on <c>PAC_2</c>.</summary>
    public static MappingResult MapBranch(RawRecord record, string scope, string layer, string assetClass) =>
        Map(record, scope, layer, assetClass, (BdgdFields.Node1, ReferenceRole.Start), (BdgdFields.Node2, ReferenceRole.End));

    public static MappingResult Map(
        RawRecord record, string scope, string layer, string assetClass, params (string Field, ReferenceRole Role)[] terminals)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(terminals);
        var key = BdgdElements.Key(record, layer);
        var point = SourceGeometry.Representative(record.Geometry);
        var references = new List<ElementReference>(terminals.Length + 1)
        {
            new(ReferenceRole.Location, BdgdFields.NamespacePonnot, null, SnapPoint: point),
        };
        if (!BdgdElements.IsGeometryOnly(record))
        {
            foreach (var (field, role) in terminals)
            {
                if (BdgdElements.NodeReference(record.Attributes, role, field, point) is { } terminal)
                    references.Add(terminal);
            }
        }

        return MappingResult.Mapped(BdgdElements.Create(record, scope, key, ElementKind.Device, assetClass, references));
    }
}
