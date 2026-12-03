using GeoAssets.Ingestion.Model;
using GeoAssets.Ingestion.Profiles.Common;
using GeoAssets.Ingestion.Profiles.Electric;
using GeoAssets.Ingestion.Sources;
using NetTopologySuite.Geometries;

namespace GeoAssets.Ingestion.Profiles.Bdgd;

/// <summary>
/// XD01-455: builds the canonical elements every BDGD mapper produces: key (layer, <c>COD_ID</c>) or a coordinate key,
/// name "{asset class display name} {COD_ID}", every raw attribute but the energy and loss columns
/// (<c>ENES_*</c>, <c>ENET_*</c>, <c>ENE_*</c>, <c>PERD_*</c>), plus a <c>{field}.label</c> for each coded field whose
/// code its domain knows (the raw code is kept).
/// </summary>
internal static class BdgdElements
{
    private static readonly string[] ExcludedPrefixes = ["ENES_", "ENET_", "ENE_", "PERD_"];

    private static readonly Dictionary<string, string> DisplayNames =
        ElectricAssetClasses.All.ToDictionary(definition => definition.Name, definition => definition.DisplayName, StringComparer.Ordinal);

    /// <summary>A record without attributes.</summary>
    public static bool IsGeometryOnly(RawRecord record) => record.Attributes.Count == 0;

    /// <summary>The record's <c>COD_ID</c>, when present and not blank.</summary>
    public static string? Id(RawRecord record) => SourceValues.Key(record.Attributes, BdgdFields.Id);

    /// <summary>(<paramref name="layer"/>, <c>COD_ID</c>), or the coordinate key of the geometry's representative point.</summary>
    public static SourceKey Key(RawRecord record, string layer)
    {
        if (Id(record) is { } naturalKey)
            return new SourceKey(BdgdFields.ProfileId, layer, naturalKey);

        var point = SourceGeometry.Representative(record.Geometry);
        return SourceKey.ForCoordinates(BdgdFields.ProfileId, layer, point.X, point.Y);
    }

    public static string? Name(string assetClass, string? id) =>
        id is null ? null : string.Concat(DisplayNames.GetValueOrDefault(assetClass, assetClass), " ", id);

    /// <summary>A reference to the electrical node in <paramref name="field"/> (snapping from <paramref name="point"/>), when the field is set.</summary>
    public static ElementReference? NodeReference(IReadOnlyDictionary<string, object?> attributes, ReferenceRole role, string field, Point point) =>
        SourceValues.Key(attributes, field) is { } node
            ? new ElementReference(role, BdgdFields.NamespacePonnot, null, SnapPoint: point, NodeKey: node)
            : null;

    public static CanonicalElement Create(
        RawRecord record,
        string scope,
        SourceKey key,
        ElementKind kind,
        string assetClass,
        IReadOnlyList<ElementReference> references) =>
        new()
        {
            Key = key,
            Kind = kind,
            AssetClass = assetClass,
            Geometry = record.Geometry,
            Scope = scope,
            Name = Name(assetClass, Id(record)),
            Completeness = IsGeometryOnly(record) ? Completeness.GeometryOnly : Completeness.Full,
            Attributes = Attributes(record.Attributes),
            References = references,
        };

    private static Dictionary<string, string> Attributes(IReadOnlyDictionary<string, object?> raw)
    {
        var attributes = new Dictionary<string, string>(raw.Count, StringComparer.Ordinal);
        foreach (var (name, value) in SourceValues.Attributes(raw))
        {
            if (IsExcluded(name))
                continue;

            attributes[name] = value;
            if (BdgdDomains.DomainOf(name) is { } domain && BdgdDomains.Label(domain, value) is { } label)
                attributes[name + ".label"] = label;
        }

        return attributes;
    }

    private static bool IsExcluded(string field)
    {
        foreach (var prefix in ExcludedPrefixes)
        {
            if (field.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}
