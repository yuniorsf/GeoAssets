using FluentAssertions;
using GeoAssets.Ingestion.Model;
using GeoAssets.Ingestion.Profiles;
using GeoAssets.Ingestion.Sources;
using GeoAssets.Ingestion.Tests.Fakes;
using Xunit;

namespace GeoAssets.Ingestion.Tests.Profiles;

public sealed class BdgdProfileTests
{
    private static readonly ISourceProfile Profile = BdgdRecords.Profile;

    private static LayerDefinition Layer(string name) => Profile.Layers.Single(l => string.Equals(l.Name, name, StringComparison.Ordinal));

    [Fact]
    public void Registry_ListsAndFindsTheBdgdProfile()
    {
        var registry = BuiltInProfiles.CreateRegistry();

        registry.ProfileIds.Should().Contain("bdgd").And.Contain("neoenergia-gse").And.Contain("equatorial-qgis-municipal");
        registry.Find("bdgd").Id.Should().Be("bdgd");
    }

    [Fact]
    public void Profile_DeclaresAFileGeodatabaseDeliveryWithAnAreaLayer()
    {
        Profile.Format.Should().Be(DeliveryFormat.FileGeodatabase);
        Profile.AreaLayer.Should().Be("ARAT");
    }

    [Fact]
    public void Layers_AreTheEightBdgdLayersInProcessingOrder()
    {
        Profile.Layers.Select(l => l.Name).Should().BeEquivalentTo(["SSDBT", "SSDMT", "SSDAT", "UNSEMT", "UNREMT", "UNCRMT", "UNTRMT", "PONNOT"]);
        Profile.Layers.Should().OnlyContain(l => string.Equals(l.FileStem, l.Name, StringComparison.Ordinal));
        Profile.Layers.OrderBy(l => l.ProcessingOrder).Select(l => l.Name).First().Should().Be("SSDBT");
        Profile.Layers.OrderBy(l => l.ProcessingOrder).Select(l => l.Name).Last().Should().Be("PONNOT");
    }

    [Theory]
    [InlineData("SSDBT", ElementKind.Segment, 10)]
    [InlineData("SSDMT", ElementKind.Segment, 20)]
    [InlineData("SSDAT", ElementKind.Segment, 20)]
    [InlineData("UNSEMT", ElementKind.Device, 30)]
    [InlineData("UNREMT", ElementKind.Device, 30)]
    [InlineData("UNCRMT", ElementKind.Device, 30)]
    [InlineData("UNTRMT", ElementKind.Device, 35)]
    [InlineData("PONNOT", ElementKind.Structure, 40)]
    public void Layers_HaveTheirKindAndProcessingOrder(string name, ElementKind kind, int order)
    {
        Layer(name).Kind.Should().Be(kind);
        Layer(name).ProcessingOrder.Should().Be(order);
    }

    [Theory]
    [InlineData("SSDBT", 3.5)]
    [InlineData("SSDMT", 1.0)]
    [InlineData("SSDAT", 1.0)]
    [InlineData("UNSEMT", 1.0)]
    [InlineData("UNREMT", 1.0)]
    [InlineData("UNCRMT", 1.0)]
    public void Layers_HaveTheirSnapTolerance(string name, double tolerance)
    {
        Layer(name).SnapToleranceMeters.Should().Be(tolerance);
    }

    [Theory]
    [InlineData("SSDBT")]
    [InlineData("SSDMT")]
    [InlineData("SSDAT")]
    public void SegmentLayers_CollectNodesAndMatchEndpointsByProximity(string name)
    {
        Layer(name).CollectsNodes.Should().BeTrue();
        Layer(name).MatchEndpointsByProximity.Should().BeTrue();
    }

    [Theory]
    [InlineData("UNSEMT")]
    [InlineData("UNREMT")]
    [InlineData("UNCRMT")]
    [InlineData("UNTRMT")]
    public void DeviceLayers_CollectNodesWithoutProximityMatching(string name)
    {
        Layer(name).CollectsNodes.Should().BeTrue();
        Layer(name).MatchEndpointsByProximity.Should().BeFalse();
    }

    [Fact]
    public void PonnotLayer_IsTheSnapTargetIndexedByItsCodeAndCollectsNoNodes()
    {
        var ponnot = Layer("PONNOT");

        ponnot.SnapTarget.Should().BeTrue();
        ponnot.CollectsNodes.Should().BeFalse();
        ponnot.IndexKeys.Should().ContainSingle().Which.Should().Be(new IndexKeyDefinition("PONNOT", "COD_ID"));
    }

    [Fact]
    public void TransformerLayer_IsIndexedByItsCodeForTheLvFeeds()
    {
        Layer("UNTRMT").IndexKeys.Should().ContainSingle().Which.Should().Be(new IndexKeyDefinition("UNTRMT", "COD_ID"));
    }

    [Fact]
    public void Layers_JoinTheCircuitTables()
    {
        Layer("SSDMT").Joins.Should().ContainSingle().Which.Should().BeEquivalentTo(new TableJoin("CTMT", "CTMT", "COD_ID", ["TEN_NOM", "NOME", "SUB", "PAC_INI"]));
        Layer("SSDAT").Joins.Should().ContainSingle().Which.Should().BeEquivalentTo(new TableJoin("CTAT", "CTAT", "COD_ID", ["TEN_NOM", "NOME"]));
        foreach (var name in new[] { "UNSEMT", "UNREMT", "UNTRMT" })
        {
            Layer(name).Joins.Should().ContainSingle().Which.Table.Should().Be("CTMT");
        }

        Layer("SSDBT").Joins.Should().BeEmpty();
        Layer("PONNOT").Joins.Should().BeEmpty();
    }

    [Fact]
    public void AssetClasses_AreTheSharedElectricClassesAndThereAreNoFallbackAliases()
    {
        Profile.AssetClasses.Select(c => c.Name).Should().Contain(["Pole", "Tower", "GeographicPoint", "Breaker", "Recloser", "Switch", "Transformer", "LvSegment", "MvSegment", "HvSegment"]);
        Profile.FallbackFieldAliases("SSDBT").Should().BeEmpty();
    }

    [Fact]
    public void FallbackFieldAliases_NullLayer_Throws()
    {
        Profile.Invoking(p => p.FallbackFieldAliases(null!)).Should().Throw<ArgumentNullException>();
    }

    [Theory]
    [InlineData("SSDBT")]
    [InlineData("ssdmt")]
    [InlineData("PONNOT")]
    [InlineData("UNTRMT")]
    public void MapperFor_KnownLayer_ReturnsAMapper(string layer)
    {
        Profile.MapperFor(layer).Should().NotBeNull();
    }

    [Fact]
    public void MapperFor_UnknownLayer_Throws()
    {
        Profile.Invoking(p => p.MapperFor("CTMT")).Should().Throw<KeyNotFoundException>();
    }

    [Fact]
    public void MapperFor_NullLayer_Throws()
    {
        Profile.Invoking(p => p.MapperFor(null!)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Mappers_MapNaturalKeysUnderTheirLayerNamespace()
    {
        var pole = BdgdRecords.Pole("POS");

        pole.Key.Should().Be(new SourceKey("bdgd", "PONNOT", "P1"));
        pole.Scope.Should().Be(ProfileRecords.Scope);
        pole.Kind.Should().Be(ElementKind.Structure);
        pole.Completeness.Should().Be(Completeness.Full);
    }
}
