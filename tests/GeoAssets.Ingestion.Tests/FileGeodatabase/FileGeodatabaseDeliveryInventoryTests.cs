using FluentAssertions;
using GeoAssets.Ingestion.FileGeodatabase;
using GeoAssets.Ingestion.Model;
using GeoAssets.Ingestion.Sources;
using GeoAssets.Ingestion.Tests.Fakes;
using OSGeo.OGR;
using Xunit;

namespace GeoAssets.Ingestion.Tests.FileGeodatabase;

public sealed class FileGeodatabaseDeliveryInventoryTests
{
    private static Task<DeliveryInventory> InspectAsync(string root) =>
        new FileGeodatabaseDeliveryInventory().InspectAsync(root, BdgdRecords.Profile, CancellationToken.None);

    private static LayerFileSet Layer(DeliveryInventory inventory, string name) =>
        inventory.Layers.Single(l => string.Equals(l.Layer, name, StringComparison.Ordinal));

    [Fact]
    public async Task Inspect_GdbFolderRoot_ReportsEveryLayerFoundInRegionBlank()
    {
        using var gdb = BdgdTestGdb.Create();

        var inventory = await InspectAsync(gdb.GdbPath);

        inventory.ProfileId.Should().Be("bdgd");
        var found = inventory.Layers.Where(l => l.Verdict != LayerVerdict.Unusable).Select(l => l.Layer);
        found.Should().Contain(["PONNOT", "SSDMT", "SSDBT", "UNSEMT", "UNTRMT"]);
        inventory.Layers.Should().OnlyContain(l => l.Region.Length == 0);
    }

    [Fact]
    public async Task Inspect_FolderHoldingOneGdb_UsesThatGdb()
    {
        using var gdb = BdgdTestGdb.Create();

        var inventory = await InspectAsync(gdb.Root);

        Layer(inventory, "PONNOT").RecordCount.Should().Be(2);
    }

    [Fact]
    public async Task Inspect_FactsOfALayer_AreCountedTypedAndProjected()
    {
        using var gdb = BdgdTestGdb.Create();

        var layer = Layer(await InspectAsync(gdb.GdbPath), "SSDMT");

        layer.Verdict.Should().Be(LayerVerdict.Usable);
        layer.RecordCount.Should().Be(1);
        layer.SourceLayer.Should().Be("SSDMT");
        layer.GeometryType.Should().Contain("Line");
        layer.SourceCrsWkt.Should().NotBeNullOrWhiteSpace();
        layer.CrsWkt.Should().Contain("UTM").And.Contain("24S");
        layer.Joins.Should().ContainSingle(j => string.Equals(j.Table, "CTMT", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Inspect_LayersTheDeliveryLacks_AreMissingLayerWarnings()
    {
        using var gdb = BdgdTestGdb.Create();

        var inventory = await InspectAsync(gdb.GdbPath);

        foreach (var name in new[] { "SSDAT", "UNREMT", "UNCRMT" })
        {
            inventory.Layers.Should().NotContain(l => string.Equals(l.Layer, name, StringComparison.Ordinal));
            inventory.Issues.Should().Contain(i =>
                string.Equals(i.Code, ImportIssueCodes.MissingLayer, StringComparison.Ordinal) &&
                i.Severity == IssueSeverity.Warning &&
                i.Subject.Contains(name, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Inspect_MissingJoinTable_IsAMissingLayerWarning()
    {
        using var gdb = BdgdTestGdb.Create(withCircuits: false);

        var inventory = await InspectAsync(gdb.GdbPath);

        inventory.Issues.Should().Contain(i =>
            string.Equals(i.Code, ImportIssueCodes.MissingLayer, StringComparison.Ordinal) &&
            i.Subject.Contains("CTMT", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Inspect_LayerNamesAreMatchedIgnoringCase()
    {
        using var builder = new FileGeodatabaseBuilder();
        builder.AddLayer(
            "ponnot",
            wkbGeometryType.wkbPoint,
            [FileGeodatabaseBuilder.Text("COD_ID")],
            [GdbRow.At(BdgdTestGdb.Point(BdgdTestGdb.Lon, BdgdTestGdb.Lat), ("COD_ID", "P1"))]).Build();

        var layer = Layer(await InspectAsync(builder.GdbPath), "PONNOT");

        layer.Verdict.Should().NotBe(LayerVerdict.Unusable);
        layer.RecordCount.Should().Be(1);
    }

    [Fact]
    public async Task Inspect_LayerFarFromTheAreaLayer_IsCorruptGeometryAndUnusable()
    {
        using var builder = new FileGeodatabaseBuilder();
        builder
            .AddLayer(
                "ARAT",
                wkbGeometryType.wkbPolygon,
                [FileGeodatabaseBuilder.Text("COD_ID")],
                [GdbRow.At(BdgdTestGdb.Area(-38.6, -13.07, -38.4, -12.87), ("COD_ID", "A1"))])
            .AddLayer(
                "PONNOT",
                wkbGeometryType.wkbPoint,
                [FileGeodatabaseBuilder.Text("COD_ID")],
                [GdbRow.At(BdgdTestGdb.Point(-45.0, -12.97), ("COD_ID", "P1"))])
            .Build();

        var inventory = await InspectAsync(builder.GdbPath);

        Layer(inventory, "PONNOT").Verdict.Should().Be(LayerVerdict.Unusable);
        inventory.Issues.Should().Contain(i =>
            string.Equals(i.Code, ImportIssueCodes.CorruptGeometry, StringComparison.Ordinal) &&
            i.Subject.Contains("PONNOT", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Inspect_WithoutAnAreaLayer_AFarAwayLayerIsCheckedAgainstBrazil()
    {
        using var builder = new FileGeodatabaseBuilder();
        builder.AddLayer(
            "PONNOT",
            wkbGeometryType.wkbPoint,
            [FileGeodatabaseBuilder.Text("COD_ID")],
            [GdbRow.At(BdgdTestGdb.Point(-80.0, -10.0), ("COD_ID", "P1"))]).Build();

        var inventory = await InspectAsync(builder.GdbPath);

        Layer(inventory, "PONNOT").Verdict.Should().Be(LayerVerdict.Unusable);
        inventory.Issues.Should().Contain(i => string.Equals(i.Code, ImportIssueCodes.CorruptGeometry, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Inspect_AnExtentWithoutASirgasUtmZone_IsOneUnsupportedCrsErrorAndEveryLayerUnusable()
    {
        using var builder = new FileGeodatabaseBuilder();
        builder.AddLayer(
            "PONNOT",
            wkbGeometryType.wkbPoint,
            [FileGeodatabaseBuilder.Text("COD_ID")],
            [GdbRow.At(BdgdTestGdb.Point(10.0, 50.0), ("COD_ID", "P1"))]).Build();

        var inventory = await InspectAsync(builder.GdbPath);

        Layer(inventory, "PONNOT").Verdict.Should().Be(LayerVerdict.Unusable);
        inventory.Issues.Should().ContainSingle(i => string.Equals(i.Code, ImportIssueCodes.UnsupportedCrs, StringComparison.Ordinal) && i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public async Task Inspect_WithoutAnAreaLayer_ALayerInsideBrazilIsUsable()
    {
        using var gdb = BdgdTestGdb.Create(withArea: false);

        var inventory = await InspectAsync(gdb.GdbPath);

        Layer(inventory, "PONNOT").Verdict.Should().Be(LayerVerdict.Usable);
        inventory.Issues.Should().NotContain(i => string.Equals(i.Code, ImportIssueCodes.CorruptGeometry, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Inspect_ManyShapesOnOneX_AreASpreadDefect()
    {
        using var builder = new FileGeodatabaseBuilder();
        var rows = Enumerable.Range(0, 1_200)
            .Select(i => GdbRow.At(BdgdTestGdb.Point(BdgdTestGdb.Lon, BdgdTestGdb.Lat + (i * 0.00001)), ("COD_ID", $"P{i}")))
            .ToList();
        builder.AddLayer("PONNOT", wkbGeometryType.wkbPoint, [FileGeodatabaseBuilder.Text("COD_ID")], rows).Build();

        var inventory = await InspectAsync(builder.GdbPath);

        Layer(inventory, "PONNOT").Verdict.Should().Be(LayerVerdict.Unusable);
        inventory.Issues.Should().Contain(i => string.Equals(i.Code, ImportIssueCodes.CorruptGeometry, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Inspect_ARootWithoutAGdb_Throws()
    {
        using var builder = new FileGeodatabaseBuilder();

        var act = () => InspectAsync(builder.Root);

        await act.Should().ThrowAsync<Exception>();
    }

    [Fact]
    public async Task Inspect_ACancelledToken_Throws()
    {
        using var gdb = BdgdTestGdb.Create();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => new FileGeodatabaseDeliveryInventory().InspectAsync(gdb.GdbPath, BdgdRecords.Profile, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }
}
