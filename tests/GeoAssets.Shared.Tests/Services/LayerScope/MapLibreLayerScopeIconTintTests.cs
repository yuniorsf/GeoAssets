using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Services.LayerScope;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerScope;

/// <summary>
/// XD01-510 — the tile points' icon tint in <see cref="MapLibreLayerScope.MarkersOf"/>: every <see cref="MapLibreMarker"/>
/// carries <see cref="MapLibreMarker.Tint"/> (<see cref="MarkerShapes.TintOf"/>: the layer's, else the type's, <c>null</c> =
/// not set) — the type's from its default layer over its own, each catalog layer's and each rule's layer's; a tint never
/// decides whether a type is sent (only its marker does); and it reaches <c>geoassets.maplibre.js</c> as <c>tint</c>.
/// </summary>
public sealed class MapLibreLayerScopeIconTintTests
{
    private static readonly JsonSerializerOptions JsInteropJson = new(JsonSerializerDefaults.Web);

    private static (IReadOnlyList<LayerRule> Rules, IReadOnlyList<Layer> Layers)? NoCatalog(string? tenantDomain, Guid assetTypeId) => null;

    private static AssetType Type(bool? tint = null, string icon = "/icons/pole.svg", Guid? defaultLayer = null, MarkerShape? shape = null) =>
        new() { Id = Guid.NewGuid(), Name = "Poste", AllowedGeometryType = GeometryType.Point, IconUrl = icon, IconTint = tint, DefaultLayerId = defaultLayer, MarkerShape = shape };

    private static Layer Layer(bool? tint = null, string icon = "", MarkerShape? shape = null) =>
        new() { Id = Guid.NewGuid(), GeometryType = GeometryType.Point, IconUrl = icon, IconTint = tint, MarkerShape = shape };

    private static MapLibreMarkerCatalog Catalog(AssetType type, IReadOnlyList<LayerRule>? rules = null, IReadOnlyList<Layer>? layers = null) =>
        new(null, type, rules ?? [], layers ?? []);

    [Fact]
    public void AMarker_IsUntinted_ByDefault() => new MapLibreMarker("icon", "/p.svg").Tint.Should().BeNull();

    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public void TheTypesMarker_CarriesItsTint(bool? tint) =>
        MapLibreLayerScope.MarkersOf(null, [Catalog(Type(tint))])[""].Single().Type
            .Should().Be(new MapLibreMarker(null, "/icons/pole.svg", tint));

    [Fact]
    public void TheTypesMarker_IsItsDefaultLayersTint_OverItsOwn()
    {
        var untinted = Layer(tint: false);
        var unset = Layer();

        MapLibreLayerScope.MarkersOf(null, [Catalog(Type(true, defaultLayer: untinted.Id), layers: [untinted])])[""].Single().Type.Tint
            .Should().BeFalse();
        MapLibreLayerScope.MarkersOf(null, [Catalog(Type(true, defaultLayer: unset.Id), layers: [unset])])[""].Single().Type.Tint
            .Should().BeTrue("the default layer sets none, so the type's");
    }

    [Fact]
    public void EveryLayer_AndEveryRulesLayer_CarryTheirTint_OverTheTypes()
    {
        var tinted = Layer(tint: true, icon: "/icons/a.svg");
        var plain = Layer(tint: false);
        var unset = Layer();
        var type = Type(true);
        var rule = new LayerRule { Id = Guid.NewGuid(), AssetTypeId = type.Id, LayerId = plain.Id, Priority = 1 };
        var orphan = new LayerRule { Id = Guid.NewGuid(), AssetTypeId = type.Id, LayerId = Guid.NewGuid(), Priority = 2 };

        var sent = MapLibreLayerScope.MarkersOf(null, [Catalog(type, [rule, orphan], [tinted, plain, unset])])[""].Single();

        sent.Layers.Select(l => l.Marker.Tint).Should().Equal(true, false, true);
        sent.Layers[0].Marker.IconUrl.Should().Be("/icons/a.svg");
        sent.Rules[0].Marker!.Tint.Should().BeFalse();
        sent.Rules[1].Marker.Should().BeNull("its layer is gone: the map uses the type's marker, tint included");
    }

    [Fact]
    public void ATint_NeverDecidesWhetherATypeIsSent()
    {
        MapLibreLayerScope.MarkersOf(null, [Catalog(Type(true, icon: ""))]).Should().BeEmpty("a tint without an icon is a circle");
        MapLibreLayerScope.MarkersOf(null, [Catalog(Type(true, icon: "/p.svg", shape: MarkerShape.Circle))]).Should().BeEmpty("a circle set over the icon");
        MapLibreLayerScope.MarkersOf(null, [Catalog(Type(false))]).Should().ContainKey("", "an untinted icon is a marker as before");
    }

    [Fact]
    public void Build_SendsTheTint_AsTint_ToTheMap()
    {
        var layer = Layer(tint: false, icon: "/icons/l.png");
        var type = Type(true);

        var json = JsonSerializer.SerializeToElement(MapLibreLayerScope.Build(null, NoCatalog, [Catalog(type, layers: [layer])]), JsInteropJson);

        var markers = json.GetProperty("tileSets")[0].GetProperty("markers")[0];
        markers.GetProperty("type").GetProperty("tint").GetBoolean().Should().BeTrue();
        markers.GetProperty("type").GetProperty("iconUrl").GetString().Should().Be("/icons/pole.svg");
        markers.GetProperty("layers")[0].GetProperty("marker").GetProperty("tint").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public void Build_AnUnsetTint_IsSentAsNull()
    {
        var json = JsonSerializer.SerializeToElement(MapLibreLayerScope.Build(null, NoCatalog, [Catalog(Type())]), JsInteropJson);

        json.GetProperty("tileSets")[0].GetProperty("markers")[0].GetProperty("type").GetProperty("tint").ValueKind
            .Should().Be(JsonValueKind.Null, "the map reads only true as tinted");
    }
}
