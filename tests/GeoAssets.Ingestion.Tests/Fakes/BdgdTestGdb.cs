using OSGeo.OGR;

namespace GeoAssets.Ingestion.Tests.Fakes;

/// <summary>A tiny BDGD-shaped delivery near Salvador (UTM 24S): two poles, a MV and a LV segment, a switch, a transformer, the area and the circuit table.</summary>
internal static class BdgdTestGdb
{
    public const double Lon = -38.5;
    public const double Lat = -12.97;

    public static string Point(double lon, double lat) => FormattableString.Invariant($"POINT ({lon} {lat})");

    public static string Line(params (double Lon, double Lat)[] points) =>
        FormattableString.Invariant($"MULTILINESTRING (({string.Join(", ", points.Select(p => FormattableString.Invariant($"{p.Lon} {p.Lat}")))}))");

    public static string Area(double west, double south, double east, double north) =>
        FormattableString.Invariant($"POLYGON (({west} {south}, {east} {south}, {east} {north}, {west} {north}, {west} {south}))");

    public static FileGeodatabaseBuilder Create(bool withArea = true, bool withCircuits = true, string name = "delivery.gdb")
    {
        var builder = new FileGeodatabaseBuilder(name);
        builder.AddLayer(
            "PONNOT",
            wkbGeometryType.wkbPoint,
            [FileGeodatabaseBuilder.Text("COD_ID"), FileGeodatabaseBuilder.Text("TIP_PN")],
            [
                GdbRow.At(Point(Lon, Lat), ("COD_ID", "P1"), ("TIP_PN", "POS")),
                GdbRow.At(Point(Lon + 0.001, Lat), ("COD_ID", "P2"), ("TIP_PN", "TOR")),
            ]);
        builder.AddLayer(
            "SSDMT",
            wkbGeometryType.wkbMultiLineString,
            [
                FileGeodatabaseBuilder.Text("COD_ID"), FileGeodatabaseBuilder.Text("PN_CON_1"), FileGeodatabaseBuilder.Text("PN_CON_2"),
                FileGeodatabaseBuilder.Text("PAC_1"), FileGeodatabaseBuilder.Text("PAC_2"), FileGeodatabaseBuilder.Text("CTMT"),
            ],
            [GdbRow.At(Line((Lon, Lat), (Lon + 0.001, Lat)), ("COD_ID", "S1"), ("PN_CON_1", "P1"), ("PN_CON_2", "P2"), ("PAC_1", "N1"), ("PAC_2", "N2"), ("CTMT", "C1"))]);
        builder.AddLayer(
            "SSDBT",
            wkbGeometryType.wkbMultiLineString,
            [
                FileGeodatabaseBuilder.Text("COD_ID"), FileGeodatabaseBuilder.Text("PN_CON_1"), FileGeodatabaseBuilder.Text("PN_CON_2"),
                FileGeodatabaseBuilder.Text("PAC_1"), FileGeodatabaseBuilder.Text("PAC_2"), FileGeodatabaseBuilder.Text("UNI_TR_MT"),
            ],
            [GdbRow.At(Line((Lon + 0.001, Lat), (Lon + 0.002, Lat)), ("COD_ID", "L1"), ("PN_CON_1", "P2"), ("PN_CON_2", null), ("PAC_1", "N3"), ("PAC_2", "N4"), ("UNI_TR_MT", "T1"))]);
        builder.AddLayer(
            "UNSEMT",
            wkbGeometryType.wkbPoint,
            [
                FileGeodatabaseBuilder.Text("COD_ID"), FileGeodatabaseBuilder.Integer("TIP_UNID"), FileGeodatabaseBuilder.Text("PAC_1"),
                FileGeodatabaseBuilder.Text("PAC_2"), FileGeodatabaseBuilder.Text("CTMT"),
            ],
            [GdbRow.At(Point(Lon, Lat), ("COD_ID", "D1"), ("TIP_UNID", 32), ("PAC_1", "N1"), ("PAC_2", "N0"), ("CTMT", "C1"))]);
        builder.AddLayer(
            "UNTRMT",
            wkbGeometryType.wkbPoint,
            [
                FileGeodatabaseBuilder.Text("COD_ID"), FileGeodatabaseBuilder.Text("PAC_1"), FileGeodatabaseBuilder.Text("PAC_2"),
                FileGeodatabaseBuilder.Text("PAC_3"), FileGeodatabaseBuilder.Text("CTMT"),
            ],
            [GdbRow.At(Point(Lon + 0.001, Lat), ("COD_ID", "T1"), ("PAC_1", "N2"), ("PAC_2", "N3"), ("PAC_3", null), ("CTMT", "C1"))]);

        if (withArea)
        {
            builder.AddLayer(
                "ARAT",
                wkbGeometryType.wkbPolygon,
                [FileGeodatabaseBuilder.Text("COD_ID")],
                [GdbRow.At(Area(Lon - 0.1, Lat - 0.1, Lon + 0.1, Lat + 0.1), ("COD_ID", "A1"))]);
        }

        if (withCircuits)
        {
            builder.AddTable(
                "CTMT",
                [
                    FileGeodatabaseBuilder.Text("COD_ID"), FileGeodatabaseBuilder.Text("TEN_NOM"), FileGeodatabaseBuilder.Text("NOME"),
                    FileGeodatabaseBuilder.Text("SUB"), FileGeodatabaseBuilder.Text("PAC_INI"),
                ],
                [GdbRow.At(null, ("COD_ID", "C1"), ("TEN_NOM", "49"), ("NOME", "ALIM-1"), ("SUB", "SE1"), ("PAC_INI", "N0"))]);
        }

        builder.Build();
        return builder;
    }
}
