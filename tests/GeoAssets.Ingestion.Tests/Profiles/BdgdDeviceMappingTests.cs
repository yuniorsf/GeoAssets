using FluentAssertions;
using GeoAssets.Ingestion.Model;
using GeoAssets.Ingestion.Tests.Fakes;
using Xunit;

namespace GeoAssets.Ingestion.Tests.Profiles;

public sealed class BdgdDeviceMappingTests
{
    [Theory]
    [InlineData(29L, "Breaker")]
    [InlineData(30L, "Breaker")]
    [InlineData(53L, "Breaker")]
    [InlineData(32L, "Recloser")]
    [InlineData(27L, "Switch")]
    [InlineData(22L, "Switch")]
    [InlineData(null, "Switch")]
    public void Unsemt_ClassIsDrivenByTheUnitType(long? unitType, string expected)
    {
        BdgdRecords.Device("UNSEMT", unitType).AssetClass.Should().Be(expected);
    }

    [Fact]
    public void Unsemt_TextUnitType_IsClassifiedAndDecoded()
    {
        var element = BdgdRecords.Device("UNSEMT", "32");

        element.AssetClass.Should().Be("Recloser");
        element.Attributes["TIP_UNID"].Should().Be("32");
        element.Attributes["TIP_UNID.label"].Should().Be("Religador");
    }

    [Fact]
    public void Unsemt_DeclaresLocationStartAndEndWithNodeKeys()
    {
        var element = BdgdRecords.Device("UNSEMT", 29L, x: 10, y: 20);

        element.Kind.Should().Be(ElementKind.Device);
        element.Key.Should().Be(new SourceKey("bdgd", "UNSEMT", "D1"));
        var location = BdgdRecords.Reference(element, ReferenceRole.Location);
        location.TargetNamespace.Should().Be("PONNOT");
        location.SnapPoint.Should().NotBeNull();
        location.SnapPoint!.X.Should().Be(10);
        location.SnapPoint.Y.Should().Be(20);
        var start = BdgdRecords.Reference(element, ReferenceRole.Start);
        start.NodeKey.Should().Be("N1");
        start.SnapPoint.Should().NotBeNull();
        BdgdRecords.Reference(element, ReferenceRole.End).NodeKey.Should().Be("N2");
    }

    [Theory]
    [InlineData("UNREMT", "VoltageRegulator")]
    [InlineData("UNCRMT", "CapacitorBank")]
    public void RegulatorAndCapacitor_HaveFixedClasses(string layer, string expected)
    {
        var element = BdgdRecords.Device(layer, 99L);

        element.AssetClass.Should().Be(expected);
        element.Key.Should().Be(new SourceKey("bdgd", layer, "D1"));
    }

    [Fact]
    public void Uncrmt_ConnectsThroughItsFirstNode()
    {
        var element = BdgdRecords.Device("UNCRMT");

        BdgdRecords.Reference(element, ReferenceRole.Connection).NodeKey.Should().Be("N1");
        element.References.Should().NotContain(r => r.Role == ReferenceRole.Start || r.Role == ReferenceRole.End);
    }

    [Fact]
    public void Untrmt_DeclaresMvAndLvSidesAndAnOptionalThirdConnection()
    {
        var withThird = BdgdRecords.Map(
            "UNTRMT",
            TestData.Point(1, 2),
            ("COD_ID", "T1"), ("PAC_1", "A"), ("PAC_2", "B"), ("PAC_3", "C"), ("PN_CON", "P1"));
        var withoutThird = BdgdRecords.Map(
            "UNTRMT",
            TestData.Point(1, 2),
            ("COD_ID", "T2"), ("PAC_1", "A"), ("PAC_2", "B"), ("PAC_3", null), ("PN_CON", "P1"));

        withThird.AssetClass.Should().Be("Transformer");
        withThird.Key.Should().Be(new SourceKey("bdgd", "UNTRMT", "T1"));
        BdgdRecords.Reference(withThird, ReferenceRole.Start).NodeKey.Should().Be("A");
        BdgdRecords.Reference(withThird, ReferenceRole.End).NodeKey.Should().Be("B");
        BdgdRecords.Reference(withThird, ReferenceRole.Connection).NodeKey.Should().Be("C");
        BdgdRecords.Reference(withThird, ReferenceRole.Location).TargetNamespace.Should().Be("PONNOT");
        withoutThird.References.Should().NotContain(r => r.Role == ReferenceRole.Connection);
    }

    [Fact]
    public void Device_WithoutPacs_HasNoNodeReferences()
    {
        var element = BdgdRecords.Map("UNSEMT", TestData.Point(1, 2), ("COD_ID", "D9"), ("TIP_UNID", 22L));

        element.References.Should().NotContain(r => r.NodeKey != null);
    }

    [Fact]
    public void Device_WithoutACode_IsKeyedByCoordinates()
    {
        var element = BdgdRecords.Device("UNSEMT", 22L, id: null, x: 7.25, y: 8.5);

        element.Key.Should().Be(SourceKey.ForCoordinates("bdgd", "UNSEMT", 7.25, 8.5));
    }

    [Fact]
    public void Device_EnergyAndLossColumnsAreExcludedAndOthersKept()
    {
        var element = BdgdRecords.Map(
            "UNTRMT",
            TestData.Point(1, 2),
            ("COD_ID", "T1"), ("PAC_1", "A"), ("PAC_2", "B"), ("ENE_05", 1.5), ("PERD_A1", 2.5), ("POT_NOM", 75.0));

        element.Attributes.Should().NotContainKey("ENE_05").And.NotContainKey("PERD_A1");
        element.Attributes["POT_NOM"].Should().Be("75");
    }

    [Fact]
    public void Device_JoinedCircuitAttributesAreCarriedAndTensionIsDecoded()
    {
        var element = BdgdRecords.Map(
            "UNSEMT",
            TestData.Point(1, 2),
            ("COD_ID", "D1"), ("TIP_UNID", 22L), ("CTMT.TEN_NOM", "49"), ("CTMT.NOME", "ALIM-1"));

        element.Attributes["CTMT.TEN_NOM"].Should().Be("49");
        element.Attributes["CTMT.TEN_NOM.label"].Should().Be("13,8 kV");
        element.Attributes["CTMT.NOME"].Should().Be("ALIM-1");
        element.Attributes.Should().NotContainKey("CTMT.NOME.label");
    }

    [Fact]
    public void Device_PhaseAndOperationFieldsAreDecoded()
    {
        var element = BdgdRecords.Map(
            "UNSEMT",
            TestData.Point(1, 2),
            ("COD_ID", "D1"), ("TIP_UNID", 22L), ("FAS_CON_P", "ABC"), ("P_N_OPE", "F"));

        element.Attributes["FAS_CON_P"].Should().Be("ABC");
        element.Attributes["FAS_CON_P.label"].Should().NotBeNullOrWhiteSpace();
        element.Attributes["P_N_OPE.label"].Should().NotBeNullOrWhiteSpace();
    }
}
