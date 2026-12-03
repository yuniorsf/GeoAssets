using FluentAssertions;
using GeoAssets.Ingestion.Model;
using GeoAssets.Ingestion.Tests.Fakes;
using Xunit;

namespace GeoAssets.Ingestion.Tests.Profiles;

public sealed class BdgdPointMappingTests
{
    [Theory]
    [InlineData("POS", "Pole")]
    [InlineData("TOR", "Tower")]
    [InlineData("PIS", "GeographicPoint")]
    [InlineData("PSU", "GeographicPoint")]
    [InlineData("0", "GeographicPoint")]
    [InlineData("", "GeographicPoint")]
    [InlineData(null, "GeographicPoint")]
    public void Ponnot_ClassIsDrivenByTheStructureType(string? type, string expected)
    {
        BdgdRecords.Pole(type).AssetClass.Should().Be(expected);
    }

    [Fact]
    public void Ponnot_IsAStructureKeyedByItsCodeWithoutReferences()
    {
        var element = BdgdRecords.Pole("POS", id: "PN-77");

        element.Key.Should().Be(new SourceKey("bdgd", "PONNOT", "PN-77"));
        element.Kind.Should().Be(ElementKind.Structure);
        element.Completeness.Should().Be(Completeness.Full);
        element.References.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Ponnot_WithoutACode_IsKeyedByItsCoordinates(string? id)
    {
        var element = BdgdRecords.Pole("POS", 123.456, 789.012, id);

        element.Key.Should().Be(SourceKey.ForCoordinates("bdgd", "PONNOT", 123.456, 789.012));
    }

    [Fact]
    public void Ponnot_GeometryOnlyRecord_IsAGeographicPointKeyedByCoordinates()
    {
        var element = BdgdRecords.Map("PONNOT", TestData.Point(1.5, 2.5));

        element.Key.Should().Be(SourceKey.ForCoordinates("bdgd", "PONNOT", 1.5, 2.5));
        element.Completeness.Should().Be(Completeness.GeometryOnly);
        element.AssetClass.Should().Be("GeographicPoint");
        element.Attributes.Should().BeEmpty();
    }

    [Fact]
    public void Ponnot_KeepsRawCodesAndAddsDecodedLabels()
    {
        var element = BdgdRecords.Map(
            "PONNOT",
            TestData.Point(1, 2),
            ("COD_ID", "P1"), ("TIP_PN", "POS"), ("ESTR", "CI"), ("MAT", "CO"), ("ALT", "10"), ("ESF", "5"), ("DESCR", "poste"));

        element.Attributes["TIP_PN"].Should().Be("POS");
        element.Attributes["TIP_PN.label"].Should().Be("Poste");
        element.Attributes["ESTR"].Should().Be("CI");
        element.Attributes["ESTR.label"].Should().Be("Circular");
        element.Attributes["MAT"].Should().Be("CO");
        element.Attributes["MAT.label"].Should().Be("Concreto");
        element.Attributes["ALT"].Should().Be("10");
        element.Attributes["ALT.label"].Should().Be("10 m");
        element.Attributes["ESF"].Should().Be("5");
        element.Attributes["ESF.label"].Should().Be("150 daN");
        element.Attributes["DESCR"].Should().Be("poste");
        element.Attributes.Should().NotContainKey("DESCR.label");
    }

    [Fact]
    public void Ponnot_CodeOutsideTheDomain_KeepsTheRawCodeWithoutALabel()
    {
        var element = BdgdRecords.Map("PONNOT", TestData.Point(1, 2), ("COD_ID", "P1"), ("TIP_PN", "ZZZ"));

        element.Attributes["TIP_PN"].Should().Be("ZZZ");
        element.Attributes.Should().NotContainKey("TIP_PN.label");
    }

    [Fact]
    public void Ponnot_NullValuesAreNotAttributes()
    {
        var element = BdgdRecords.Map("PONNOT", TestData.Point(1, 2), ("COD_ID", "P1"), ("TIP_PN", null), ("ESTR", null));

        element.Attributes.Should().NotContainKey("TIP_PN").And.NotContainKey("TIP_PN.label").And.NotContainKey("ESTR");
    }

    [Fact]
    public void Ponnot_NumericCodeIsDecodedThroughItsInvariantText()
    {
        var element = BdgdRecords.Map("PONNOT", TestData.Point(1, 2), ("COD_ID", "P1"), ("ALT", 10L));

        element.Attributes["ALT"].Should().Be("10");
        element.Attributes["ALT.label"].Should().Be("10 m");
    }

    [Theory]
    [InlineData("ENE_01")]
    [InlineData("ENES_12")]
    [InlineData("ENET_03")]
    [InlineData("PERD_A1")]
    public void Ponnot_EnergyAndLossColumnsAreExcluded(string column)
    {
        var element = BdgdRecords.Map("PONNOT", TestData.Point(1, 2), ("COD_ID", "P1"), (column, 12.5), ("DESCR", "kept"));

        element.Attributes.Should().NotContainKey(column);
        element.Attributes.Should().ContainKey("DESCR");
    }
}
