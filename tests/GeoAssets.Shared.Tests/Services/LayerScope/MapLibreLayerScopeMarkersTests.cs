using System.Globalization;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Services.LayerScope;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerScope;

/// <summary>
/// XD01-509 — the tile points' markers in <see cref="MapLibreLayerScope"/>: <see cref="MapLibreLayerScope.MarkersOf"/> sends
/// only the asset types that may hold points and some marker of which isn't a circle — each with its default (type) marker,
/// every catalog layer's (laid over the type's), and its rules in evaluation order (a rule whose layer is gone has no
/// marker) — per tile set (tenant domain), the first catalog of a tenant and type winning; and <see cref="MapLibreLayerScope.Build(ProjectLayerScope?, Func{string?, Guid, ValueTuple{IReadOnlyList{LayerRule}, IReadOnlyList{Layer}}?}, IReadOnlyList{MapLibreMarkerCatalog})"/>
/// carries them with or without a scope, and is <c>null</c> only with neither.
/// </summary>
public sealed class MapLibreLayerScopeMarkersTests
{
    private const string Coelba = "coelba.local";

    private static (IReadOnlyList<LayerRule> Rules, IReadOnlyList<Layer> Layers)? NoCatalog(string? tenantDomain, Guid assetTypeId) => null;

    private static string Id(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);

    private static AssetType Type(MarkerShape? shape = null, GeometryType? geometry = GeometryType.Point, string icon = "", Guid? defaultLayer = null) =>
        new() { Id = Guid.NewGuid(), Name = "Poste", AllowedGeometryType = geometry, MarkerShape = shape, IconUrl = icon, DefaultLayerId = defaultLayer };

    private static Layer Layer(MarkerShape? shape = null, string icon = "") =>
        new() { Id = Guid.NewGuid(), GeometryType = GeometryType.Point, MarkerShape = shape, IconUrl = icon };

    private static LayerRule Rule(AssetType type, Guid layerId, int priority, string value) => new()
    {
        Id = Guid.NewGuid(),
        AssetTypeId = type.Id,
        LayerId = layerId,
        Priority = priority,
        Conditions = [new LayerRuleCondition { Attribute = "occupancyClass", Operator = LayerRuleOperator.Equals, Value = value }],
    };

    private static MapLibreMarkerCatalog Catalog(AssetType type, IReadOnlyList<LayerRule>? rules = null, IReadOnlyList<Layer>? layers = null, string? tenant = null) =>
        new(tenant, type, rules ?? [], layers ?? []);

    // ── MarkersOf ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void MarkersOf_AllCircles_IsEmpty()
    {
        var circleLayer = Layer(MarkerShape.Circle);
        var type = Type(defaultLayer: circleLayer.Id);

        MapLibreLayerScope.MarkersOf(null, [Catalog(type, [Rule(type, circleLayer.Id, 1, "x")], [circleLayer, Layer()])]).Should().BeEmpty();
    }

    [Fact]
    public void MarkersOf_AnIconTypeWithoutAUrl_IsACircle_AndNotSent() =>
        MapLibreLayerScope.MarkersOf(null, [Catalog(Type(MarkerShape.Icon))]).Should().BeEmpty();

    [Theory]
    [InlineData(GeometryType.LineString)]
    [InlineData(GeometryType.Polygon)]
    public void MarkersOf_ATypeThatHoldsNoPoints_IsNotSent(GeometryType geometry) =>
        MapLibreLayerScope.MarkersOf(null, [Catalog(Type(MarkerShape.Triangle, geometry))]).Should().BeEmpty();

    [Theory]
    [InlineData(null)]
    [InlineData(GeometryType.Point)]
    [InlineData(GeometryType.Raw)]
    public void MarkersOf_ATypeThatMayHoldPoints_WithAShapedMarker_IsSent(GeometryType? geometry)
    {
        var type = Type(MarkerShape.Triangle, geometry);

        var markers = MapLibreLayerScope.MarkersOf(null, [Catalog(type)]);

        markers.Keys.Should().Equal("");
        var sent = markers[""].Single();
        sent.AssetTypeId.Should().Be(Id(type.Id));
        sent.Type.Should().Be(new MapLibreMarker("triangle", null));
        sent.Layers.Should().BeEmpty();
        sent.Rules.Should().BeEmpty();
    }

    [Fact]
    public void MarkersOf_ATypeWithOnlyAnIconUrl_IsSent_AsAnIconWithNoShape()
    {
        var type = Type(icon: " https://gw.example/pole.svg ");

        MapLibreLayerScope.MarkersOf(null, [Catalog(type)])[""].Single().Type
            .Should().Be(new MapLibreMarker(null, "https://gw.example/pole.svg"));
    }

    [Fact]
    public void MarkersOf_TheTypesMarker_IsItsDefaultLayersOverItsOwn()
    {
        var star = Layer(MarkerShape.Star, "layer.png");
        var plain = Layer();

        var withShapedDefault = Type(MarkerShape.Triangle, defaultLayer: star.Id);
        var withPlainDefault = Type(MarkerShape.Triangle, icon: "type.png", defaultLayer: plain.Id);

        MapLibreLayerScope.MarkersOf(null, [Catalog(withShapedDefault, layers: [star, plain])])[""].Single().Type
            .Should().Be(new MapLibreMarker("star", "layer.png"));
        MapLibreLayerScope.MarkersOf(null, [Catalog(withPlainDefault, layers: [star, plain])])[""].Single().Type
            .Should().Be(new MapLibreMarker("triangle", "type.png"));
    }

    [Fact]
    public void MarkersOf_ACircleTypeWithOneShapedLayer_SendsEveryLayer_EachOverTheType()
    {
        var star = Layer(MarkerShape.Star);
        var plain = Layer();
        var icon = Layer(icon: "pole.png");
        var type = Type();

        var sent = MapLibreLayerScope.MarkersOf(null, [Catalog(type, layers: [star, plain, icon])])[""].Single();

        sent.Type.Should().Be(new MapLibreMarker(null, null));
        sent.Layers.Should().Equal(
            new MapLibreLayerMarker(Id(star.Id), new MapLibreMarker("star", null)),
            new MapLibreLayerMarker(Id(plain.Id), new MapLibreMarker(null, null)),
            new MapLibreLayerMarker(Id(icon.Id), new MapLibreMarker(null, "pole.png")));
    }

    [Fact]
    public void MarkersOf_TheRules_InPriorityOrder_WithTheirConditions_AndTheirLayersMarker_NullWhenTheLayerIsGone()
    {
        var star = Layer(MarkerShape.Star);
        var type = Type(MarkerShape.Triangle);
        var late = Rule(type, star.Id, 5, "OverCapacity");
        var early = Rule(type, Guid.NewGuid(), 1, "Ok");
        var otherType = new LayerRule { Id = Guid.NewGuid(), AssetTypeId = Guid.NewGuid(), LayerId = star.Id, Priority = 0 };

        var rules = MapLibreLayerScope.MarkersOf(null, [Catalog(type, [late, otherType, early], [star])])[""].Single().Rules;

        rules.Select(r => r.RuleId).Should().Equal(Id(early.Id), Id(late.Id));
        rules[0].Marker.Should().BeNull("its layer is gone: the type's default applies");
        rules[1].Marker.Should().Be(new MapLibreMarker("star", null));
        rules[1].Conditions.Should().ContainSingle();
    }

    [Fact]
    public void MarkersOf_TheScopesPriorityOverrides_OrderTheRules()
    {
        var star = Layer(MarkerShape.Star);
        var type = Type(MarkerShape.Triangle);
        var first = Rule(type, star.Id, 1, "a");
        var second = Rule(type, star.Id, 2, "b");
        var scope = new ProjectLayerScope
        {
            RuleOverrides = [new ProjectRuleOverride { AssetTypeId = type.Id, RuleId = first.Id, PriorityOverride = 9 }],
        };

        MapLibreLayerScope.MarkersOf(scope, [Catalog(type, [first, second], [star])])[""].Single().Rules.Select(r => r.RuleId)
            .Should().Equal(Id(second.Id), Id(first.Id));
    }

    [Fact]
    public void MarkersOf_EqualPriorities_KeepTheCatalogsOrder()
    {
        var star = Layer(MarkerShape.Star);
        var type = Type();
        var a = Rule(type, star.Id, 1, "a");
        var b = Rule(type, star.Id, 1, "b");

        MapLibreLayerScope.MarkersOf(null, [Catalog(type, [b, a], [star])])[""].Single().Rules.Select(r => r.RuleId)
            .Should().Equal(Id(b.Id), Id(a.Id));
    }

    [Fact]
    public void MarkersOf_GroupsByTenant_TheFirstCatalogOfATenantAndTypeWinning_DomainsIgnoringCase()
    {
        var type = Type(MarkerShape.Triangle);
        var sameTypeDiamond = new AssetType { Id = type.Id, Name = "Poste", AllowedGeometryType = GeometryType.Point, MarkerShape = MarkerShape.Diamond };

        var markers = MapLibreLayerScope.MarkersOf(null,
        [
            Catalog(type),
            Catalog(sameTypeDiamond),
            Catalog(sameTypeDiamond, tenant: "COELBA.local"),
            Catalog(type, tenant: Coelba),
        ]);

        markers.Keys.Should().BeEquivalentTo("", "COELBA.local");
        markers[""].Single().Type.Shape.Should().Be("triangle");
        markers[Coelba].Single().Type.Shape.Should().Be("diamond", "the silo's first catalog of the type");
    }

    [Fact]
    public void MarkersOf_RequiresTheCatalogs() =>
        FluentActions.Invoking(() => MapLibreLayerScope.MarkersOf(null, null!)).Should().Throw<ArgumentNullException>();

    // ── Build ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Build_NoScope_NoShapedMarker_IsNull()
    {
        MapLibreLayerScope.Build(null, NoCatalog, []).Should().BeNull();
        MapLibreLayerScope.Build(null, NoCatalog, [Catalog(Type())]).Should().BeNull();
    }

    [Fact]
    public void Build_TheTwoArgumentOverload_SendsNoMarkers()
    {
        var scope = new ProjectLayerScope { Overrides = [new ProjectLayerOverride { LayerId = Guid.NewGuid(), Visible = false }] };

        MapLibreLayerScope.Build(scope, NoCatalog)!.TileSets.Should().OnlyContain(s => s.Markers.Count == 0);
    }

    [Fact]
    public void Build_RequiresTheMarkerCatalogs() =>
        FluentActions.Invoking(() => MapLibreLayerScope.Build(null, NoCatalog, null!)).Should().Throw<ArgumentNullException>();

    [Fact]
    public void Build_NoScope_ShapedMarkers_MakeATileSetPerTenant_WithOnlyMarkers()
    {
        var kernelType = Type(MarkerShape.Triangle);
        var siloType = Type(MarkerShape.Star);

        var built = MapLibreLayerScope.Build(null, NoCatalog, [Catalog(kernelType), Catalog(siloType, tenant: Coelba)])!;

        built.TileSets.Select(s => s.TenantDomain).Should().Equal("", Coelba);
        built.TileSets.Should().OnlyContain(s => s.Layers.Count == 0 && s.Rules.Count == 0 && s.Classifications.Count == 0 && s.Labels.Count == 0);
        built.TileSets[0].Markers.Single().AssetTypeId.Should().Be(Id(kernelType.Id));
        built.TileSets[1].Markers.Single().AssetTypeId.Should().Be(Id(siloType.Id));
    }

    [Fact]
    public void Build_AScopeOfOneTenant_AndMarkersOfAnother_HasBothTileSets()
    {
        var siloType = Type(MarkerShape.Star);
        var scope = new ProjectLayerScope
        {
            Overrides = [new ProjectLayerOverride { LayerId = Guid.NewGuid(), Visible = false }],
        };

        var built = MapLibreLayerScope.Build(scope, NoCatalog, [Catalog(siloType, tenant: Coelba)])!;

        built.TileSets.Select(s => s.TenantDomain).Should().Equal("", Coelba);
        built.TileSets[0].Markers.Should().BeEmpty();
        built.TileSets[0].Layers.Should().ContainSingle();
        built.TileSets[1].Markers.Should().ContainSingle();
    }

    [Fact]
    public void Build_AnEmptyScope_WithoutMarkers_HasNoTileSets() =>
        MapLibreLayerScope.Build(new ProjectLayerScope(), NoCatalog, [Catalog(Type())])!.TileSets.Should().BeEmpty();
}
