using FluentAssertions;
using GeoAssets.Ingestion.FileGeodatabase;
using GeoAssets.Ingestion.Sources;
using GeoAssets.Ingestion.Tests.Fakes;
using OSGeo.OGR;
using Xunit;

namespace GeoAssets.Ingestion.Tests.FileGeodatabase;

public sealed class FileGeodatabaseFeatureSourceTests
{
    private static async Task<LayerFileSet> LayerAsync(string gdbPath, string name) =>
        (await new FileGeodatabaseDeliveryInventory().InspectAsync(gdbPath, BdgdRecords.Profile, CancellationToken.None))
        .Layers.Single(l => string.Equals(l.Layer, name, StringComparison.Ordinal));

    private static async Task<List<RawRecord>> ReadAllAsync(LayerFileSet layer, CancellationToken cancellationToken = default)
    {
        var records = new List<RawRecord>();
        await foreach (var record in new FileGeodatabaseFeatureSource().ReadAsync(layer, cancellationToken))
        {
            records.Add(record);
        }

        return records;
    }

    [Fact]
    public async Task Read_StreamsEveryRecordWithItsFidAndAttributes()
    {
        using var gdb = BdgdTestGdb.Create();

        var records = await ReadAllAsync(await LayerAsync(gdb.GdbPath, "PONNOT"));

        records.Should().HaveCount(2);
        records.Select(r => r.RecordNumber).Should().OnlyHaveUniqueItems();
        records.Select(r => r.Attributes["COD_ID"]).Should().BeEquivalentTo(["P1", "P2"]);
        records[0].Attributes["TIP_PN"].Should().Be("POS");
    }

    [Fact]
    public async Task Read_GeometryIsInWorkingUtmMetersWithoutSrid()
    {
        using var gdb = BdgdTestGdb.Create();

        var records = await ReadAllAsync(await LayerAsync(gdb.GdbPath, "PONNOT"));

        var point = records.Single(r => string.Equals((string?)r.Attributes["COD_ID"], "P1", StringComparison.Ordinal)).Geometry;
        point.SRID.Should().Be(0);
        point.Coordinate.X.Should().BeInRange(400_000, 600_000);
        point.Coordinate.Y.Should().BeGreaterThan(1_000_000);
    }

    [Fact]
    public async Task Read_LineGeometry_KeepsItsVertices()
    {
        using var gdb = BdgdTestGdb.Create();

        var records = await ReadAllAsync(await LayerAsync(gdb.GdbPath, "SSDMT"));

        var line = records.Single().Geometry;
        line.NumPoints.Should().Be(2);
        line.Length.Should().BeInRange(90, 130);
    }

    [Fact]
    public async Task Read_JoinedTableFields_AreAttributesNamedTableDotField()
    {
        using var gdb = BdgdTestGdb.Create();

        var record = (await ReadAllAsync(await LayerAsync(gdb.GdbPath, "SSDMT"))).Single();

        record.Attributes["CTMT.TEN_NOM"].Should().Be("49");
        record.Attributes["CTMT.NOME"].Should().Be("ALIM-1");
        record.Attributes["CTMT.SUB"].Should().Be("SE1");
        record.Attributes["CTMT.PAC_INI"].Should().Be("N0");
    }

    [Fact]
    public async Task Read_NullAttributeValue_IsNull()
    {
        using var gdb = BdgdTestGdb.Create();

        var record = (await ReadAllAsync(await LayerAsync(gdb.GdbPath, "SSDBT"))).Single();

        record.Attributes["PN_CON_2"].Should().BeNull();
        record.Attributes["PN_CON_1"].Should().Be("P2");
    }

    [Fact]
    public async Task Read_IntegerAttribute_IsALong()
    {
        using var gdb = BdgdTestGdb.Create();

        var record = (await ReadAllAsync(await LayerAsync(gdb.GdbPath, "UNSEMT"))).Single();

        record.Attributes["TIP_UNID"].Should().Be(32L);
    }

    [Fact]
    public async Task Read_RealAndDateAttributes_KeepTheirTypes()
    {
        using var builder = new FileGeodatabaseBuilder();
        builder.AddLayer(
            "PONNOT",
            wkbGeometryType.wkbPoint,
            [FileGeodatabaseBuilder.Text("COD_ID"), FileGeodatabaseBuilder.Real("ALT_M"), FileGeodatabaseBuilder.Date("DAT")],
            [GdbRow.At(BdgdTestGdb.Point(BdgdTestGdb.Lon, BdgdTestGdb.Lat), ("COD_ID", "P1"), ("ALT_M", 12.5), ("DAT", new DateTime(2024, 3, 5, 0, 0, 0, DateTimeKind.Unspecified)))]).Build();

        var record = (await ReadAllAsync(await LayerAsync(builder.GdbPath, "PONNOT"))).Single();

        record.Attributes["ALT_M"].Should().Be(12.5);
        record.Attributes["DAT"].Should().BeOfType<DateTime>().Which.Date.Should().Be(new DateTime(2024, 3, 5, 0, 0, 0, DateTimeKind.Unspecified));
    }

    [Fact]
    public async Task Read_ACancelledToken_StopsTheStream()
    {
        using var gdb = BdgdTestGdb.Create();
        var layer = await LayerAsync(gdb.GdbPath, "PONNOT");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => ReadAllAsync(layer, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Read_CancelledMidStream_StopsAtTheNextRecord()
    {
        using var gdb = BdgdTestGdb.Create();
        var layer = await LayerAsync(gdb.GdbPath, "PONNOT");
        using var cts = new CancellationTokenSource();
        var seen = 0;

        var act = async () =>
        {
            await foreach (var _ in new FileGeodatabaseFeatureSource().ReadAsync(layer, cts.Token))
            {
                seen++;
                await cts.CancelAsync();
            }
        };

        await act.Should().ThrowAsync<OperationCanceledException>();
        seen.Should().Be(1);
    }

    [Fact]
    public async Task Read_AnUnreadableContainer_ThrowsInvalidData()
    {
        using var gdb = BdgdTestGdb.Create();
        var layer = (await LayerAsync(gdb.GdbPath, "PONNOT")) with
        {
            GeometryPath = Path.Combine(gdb.Root, "missing.gdb"),
            AttributeTablePath = Path.Combine(gdb.Root, "missing.gdb"),
        };

        var act = () => ReadAllAsync(layer);

        await act.Should().ThrowAsync<InvalidDataException>();
    }
}
