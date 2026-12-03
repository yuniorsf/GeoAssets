using GeoAssets.Ingestion.Model;
using GeoAssets.Ingestion.Profiles;
using NetTopologySuite.Geometries;

namespace GeoAssets.Ingestion.Tests.Fakes;

internal static class BdgdRecords
{
    public const string ProfileId = "bdgd";

    public static readonly ISourceProfile Profile = BuiltInProfiles.CreateRegistry().Find(ProfileId);

    public static CanonicalElement Map(string layer, Geometry geometry, params (string Name, object? Value)[] attributes) =>
        ProfileRecords.Map(Profile, ProfileRecords.Record(layer, geometry, attributes)).Element!;

    public static MappingResult MapResult(string layer, Geometry geometry, params (string Name, object? Value)[] attributes) =>
        ProfileRecords.Map(Profile, ProfileRecords.Record(layer, geometry, attributes));

    public static ElementReference Reference(CanonicalElement element, ReferenceRole role) =>
        element.References.Single(r => r.Role == role);

    public static CanonicalElement Pole(string? type, double x = 100, double y = 200, string? id = "P1") =>
        Map("PONNOT", TestData.Point(x, y), ("COD_ID", id), ("TIP_PN", type));

    public static CanonicalElement Device(string layer, object? unitType = null, string? id = "D1", double x = 100, double y = 200) =>
        Map(layer, TestData.Point(x, y), ("COD_ID", id), ("TIP_UNID", unitType), ("PAC_1", "N1"), ("PAC_2", "N2"), ("PN_CON", "P1"));

    public static CanonicalElement Segment(string layer, string? id = "S1", params (string Name, object? Value)[] extra) =>
        Map(
            layer,
            TestData.MultiLine(TestData.Line((0, 0), (5, 0), (10, 0))),
            [("COD_ID", id), ("PN_CON_1", "P1"), ("PN_CON_2", "P2"), ("PAC_1", "N1"), ("PAC_2", "N2"), .. extra]);
}
