using FluentAssertions;
using GeoAssets.Ingestion.FileGeodatabase;
using GeoAssets.Ingestion.Profiles;
using GeoAssets.Ingestion.Tests.Fakes;
using OSGeo.OGR;
using Xunit;

namespace GeoAssets.Ingestion.Tests.FileGeodatabase;

public sealed class JoinTableCacheTests : IDisposable
{
    private readonly FileGeodatabaseBuilder _builder = new();

    public void Dispose() => _builder.Dispose();

    private GdbDataSource Open()
    {
        _builder
            .AddTable(
                "CTMT",
                [
                    FileGeodatabaseBuilder.Text("COD_ID"), FileGeodatabaseBuilder.Text("TEN_NOM"), FileGeodatabaseBuilder.Text("NOME"),
                    FileGeodatabaseBuilder.Long("COUNT"), FileGeodatabaseBuilder.Real("RATIO"),
                ],
                [
                    GdbRow.At(null, ("COD_ID", "C1"), ("TEN_NOM", "49"), ("NOME", "ALIM-1"), ("COUNT", 5L), ("RATIO", 0.5)),
                    GdbRow.At(null, ("COD_ID", "C2"), ("TEN_NOM", "72"), ("NOME", null), ("COUNT", 7L), ("RATIO", 1.5)),
                ])
            .AddLayer(
                "SSDMT",
                wkbGeometryType.wkbPoint,
                [FileGeodatabaseBuilder.Text("COD_ID")],
                [GdbRow.At("POINT (-38.5 -12.97)", ("COD_ID", "S1"))])
            .Build();
        return GdbDataSource.OpenReadOnly(_builder.GdbPath);
    }

    [Fact]
    public void Load_IndexesTheJoinedFieldsByTheKeyFieldValue()
    {
        using var gdb = Open();
        var join = new TableJoin("CTMT", "CTMT", "COD_ID", ["TEN_NOM", "NOME"]);

        var table = new JoinTableCache().Load(gdb, join);

        table.Should().HaveCount(2);
        table["C1"]["TEN_NOM"].Should().Be("49");
        table["C1"]["NOME"].Should().Be("ALIM-1");
        table["C2"]["TEN_NOM"].Should().Be("72");
        table["C2"]["NOME"].Should().BeNull();
    }

    [Fact]
    public void Load_ReadsOnlyTheRequestedFields()
    {
        using var gdb = Open();
        var join = new TableJoin("CTMT", "CTMT", "COD_ID", ["TEN_NOM"]);

        var table = new JoinTableCache().Load(gdb, join);

        table["C1"].Keys.Should().BeEquivalentTo(["TEN_NOM"]);
    }

    [Fact]
    public void Load_ConvertsNumericFieldsLikeTheSource()
    {
        using var gdb = Open();
        var join = new TableJoin("CTMT", "CTMT", "COD_ID", ["COUNT", "RATIO"]);

        var table = new JoinTableCache().Load(gdb, join);

        table["C1"]["COUNT"].Should().Be(5L);
        table["C1"]["RATIO"].Should().Be(0.5);
    }

    [Fact]
    public void Load_TheSameJoinTwice_ReturnsTheSameContent()
    {
        using var gdb = Open();
        var join = new TableJoin("CTMT", "CTMT", "COD_ID", ["TEN_NOM"]);
        var cache = new JoinTableCache();

        var first = cache.Load(gdb, join);
        var second = cache.Load(gdb, join);

        second.Should().BeSameAs(first);
    }

    [Fact]
    public void Load_DifferentJoinsOfTheSameTable_AreKeptApart()
    {
        using var gdb = Open();
        var cache = new JoinTableCache();

        var names = cache.Load(gdb, new TableJoin("CTMT", "CTMT", "COD_ID", ["NOME"]));
        var tensions = cache.Load(gdb, new TableJoin("CTMT", "CTMT", "COD_ID", ["TEN_NOM"]));

        names["C1"].Keys.Should().BeEquivalentTo(["NOME"]);
        tensions["C1"].Keys.Should().BeEquivalentTo(["TEN_NOM"]);
    }
}
