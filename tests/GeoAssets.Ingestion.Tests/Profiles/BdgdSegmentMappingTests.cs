using FluentAssertions;
using GeoAssets.Ingestion.Model;
using GeoAssets.Ingestion.Tests.Fakes;
using Xunit;

namespace GeoAssets.Ingestion.Tests.Profiles;

public sealed class BdgdSegmentMappingTests
{
    [Theory]
    [InlineData("SSDBT", "LvSegment")]
    [InlineData("SSDMT", "MvSegment")]
    [InlineData("SSDAT", "HvSegment")]
    public void Segments_ClassIsDrivenByTheLayer(string layer, string expected)
    {
        var element = BdgdRecords.Segment(layer);

        element.AssetClass.Should().Be(expected);
        element.Kind.Should().Be(ElementKind.Segment);
        element.Key.Should().Be(new SourceKey("bdgd", layer, "S1"));
    }

    [Theory]
    [InlineData("SSDBT")]
    [InlineData("SSDMT")]
    [InlineData("SSDAT")]
    public void Segments_DeclareStartAndEndByPonnotKeyAndNode(string layer)
    {
        var element = BdgdRecords.Segment(layer);

        var start = BdgdRecords.Reference(element, ReferenceRole.Start);
        start.TargetNamespace.Should().Be("PONNOT");
        start.TargetKey.Should().Be("P1");
        start.NodeKey.Should().Be("N1");
        start.SnapPoint!.X.Should().Be(0);
        var end = BdgdRecords.Reference(element, ReferenceRole.End);
        end.TargetKey.Should().Be("P2");
        end.NodeKey.Should().Be("N2");
        end.SnapPoint!.X.Should().Be(10);
    }

    [Fact]
    public void LvSegmentOfAConnectionBranch_HasNoNodeKeys()
    {
        var element = BdgdRecords.Segment("SSDBT", "SEG_C");

        BdgdRecords.Reference(element, ReferenceRole.Start).NodeKey.Should().BeNull();
        BdgdRecords.Reference(element, ReferenceRole.End).NodeKey.Should().BeNull();
        BdgdRecords.Reference(element, ReferenceRole.Start).TargetKey.Should().Be("P1");
    }

    [Fact]
    public void MvSegmentWhoseCodeEndsInC_KeepsItsNodeKeys()
    {
        BdgdRecords.Reference(BdgdRecords.Segment("SSDMT", "SEG_C"), ReferenceRole.Start).NodeKey.Should().Be("N1");
    }

    [Fact]
    public void LvSegment_IsFedByItsTransformer()
    {
        var element = BdgdRecords.Segment("SSDBT", "S1", ("UNI_TR_MT", "T1"));

        var fedBy = BdgdRecords.Reference(element, ReferenceRole.FedBy);
        fedBy.TargetNamespace.Should().Be("UNTRMT");
        fedBy.TargetKey.Should().Be("T1");
    }

    [Fact]
    public void LvSegment_WithoutATransformer_HasNoFedByReference()
    {
        BdgdRecords.Segment("SSDBT", "S1", ("UNI_TR_MT", null)).References.Should().NotContain(r => r.Role == ReferenceRole.FedBy);
    }

    [Fact]
    public void Segments_WithoutPonnotCodesOrPacs_FallBackToSnapOnly()
    {
        var element = BdgdRecords.Map("SSDMT", TestData.MultiLine(TestData.Line((0, 0), (10, 0))), ("COD_ID", "S2"));

        element.References.Should().OnlyContain(r => r.TargetKey == null && r.NodeKey == null && r.SnapPoint != null);
        element.References.Select(r => r.Role).Should().BeEquivalentTo([ReferenceRole.Start, ReferenceRole.End]);
    }

    [Fact]
    public void Segment_WithoutACode_IsKeyedByItsFirstCoordinate()
    {
        var element = BdgdRecords.Segment("SSDBT", id: null);

        element.Key.Namespace.Should().Be("SSDBT");
        element.Key.NaturalKey.Should().StartWith("xy:");
    }

    [Fact]
    public void Segment_GeometryOnlyRecord_IsGeometryOnly()
    {
        BdgdRecords.Map("SSDBT", TestData.MultiLine(TestData.Line((0, 0), (10, 0)))).Completeness.Should().Be(Completeness.GeometryOnly);
    }

    [Fact]
    public void MvSegment_CarriesJoinedCircuitAttributesWithDecodedTension()
    {
        var element = BdgdRecords.Segment("SSDMT", "S1", ("CTMT.TEN_NOM", "72"), ("CTMT.SUB", "SE1"));

        element.Attributes["CTMT.TEN_NOM.label"].Should().Be("34,5 kV");
        element.Attributes["CTMT.SUB"].Should().Be("SE1");
    }

    [Fact]
    public void HvSegment_DecodesTheJoinedCtatTension()
    {
        var element = BdgdRecords.Segment("SSDAT", "S1", ("CTAT.TEN_NOM", "10"));

        element.Attributes["CTAT.TEN_NOM.label"].Should().Be("220 V");
    }

    [Fact]
    public void Segment_EnergyAndLossColumnsAreExcluded()
    {
        var element = BdgdRecords.Segment("SSDMT", "S1", ("ENES_01", 1.0), ("ENET_01", 1.0), ("PERD_A1", 1.0), ("COMP", 12.5));

        element.Attributes.Keys.Should().NotContain(["ENES_01", "ENET_01", "PERD_A1"]);
        element.Attributes["COMP"].Should().Be("12.5");
    }
}
