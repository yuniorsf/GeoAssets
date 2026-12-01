using System.Globalization;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.LayerLegend;
using Xunit;
using static GeoAssets.Shared.Tests.Services.LayerLegend.LegendFixtures;

namespace GeoAssets.Shared.Tests.Services.LayerLegend;

/// <summary>
/// XD01-509 — the legend's point markers: a swatch carries the shape of its layer (else its asset type's) and of the Project's
/// overrides laid over it, as the map resolves it; its <see cref="LayerLegendSwatch.Marker"/> is the effective shape; an icon
/// is drawn only from an allowed origin (<see cref="LayerLegendSwatchSvg.PointMarker"/>), and every built-in shape is an SVG
/// polygon (<see cref="LayerLegendSwatchSvg.ShapePoints"/>, <see cref="MarkerShapeOutlines"/>).
/// </summary>
public sealed class LayerLegendMarkerTests
{
    private static LayerLegendSwatch PointSwatch(MarkerShape? shape = null, string? icon = null, double radius = 6) =>
        new(GeometryType.Point, "#111111", "#222222", 0.5, 2, radius, null, icon, MarkerShape: shape);

    // ── Swatch ───────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null, null, MarkerShape.Circle)]
    [InlineData(null, "pole.svg", MarkerShape.Icon)]
    [InlineData(MarkerShape.Icon, null, MarkerShape.Circle)]
    [InlineData(MarkerShape.Triangle, "pole.svg", MarkerShape.Triangle)]
    [InlineData(MarkerShape.Star, null, MarkerShape.Star)]
    public void Marker_IsTheEffectiveShape(MarkerShape? shape, string? icon, MarkerShape expected) =>
        PointSwatch(shape, icon).Marker.Should().Be(expected);

    [Fact]
    public void FromLayer_CarriesTheLayersShape()
    {
        var layer = Layer("L");
        layer.MarkerShape = MarkerShape.Diamond;

        LayerLegendSwatches.FromLayer(layer).MarkerShape.Should().Be(MarkerShape.Diamond);
    }

    [Fact]
    public void Default_CarriesTheTypesShapeAndIcon()
    {
        var type = Type("Poste");
        type.MarkerShape = MarkerShape.Icon;
        type.IconUrl = "/icons/poste.svg";

        var swatch = LayerLegendSwatches.Default(type);

        swatch.MarkerShape.Should().Be(MarkerShape.Icon);
        swatch.IconUrl.Should().Be("/icons/poste.svg");
        swatch.Marker.Should().Be(MarkerShape.Icon);
    }

    [Fact]
    public void Default_OfATypeWithoutAMarker_IsAsBefore()
    {
        var type = Type("Poste");

        LayerLegendSwatches.Default(type).Should().Be(new LayerLegendSwatch(GeometryType.Point, "#112233", "#112233", 0.35, 3, 8, null, null));
    }

    [Fact]
    public void ForAssetType_TheDefaultLayerWithoutAShape_TakesTheTypes_AndItsOwnWins()
    {
        var plain = Layer("Plain");
        var shaped = Layer("Shaped");
        shaped.MarkerShape = MarkerShape.Cross;
        var type = Type("Poste", defaultLayerId: plain.Id);
        type.MarkerShape = MarkerShape.Triangle;
        type.IconUrl = "type.png";

        LayerLegendSwatches.ForAssetType(type, [plain]).Should().Match<LayerLegendSwatch>(s => s.MarkerShape == MarkerShape.Triangle && s.IconUrl == "type.png");

        type.DefaultLayerId = shaped.Id;
        LayerLegendSwatches.ForAssetType(type, [shaped]).MarkerShape.Should().Be(MarkerShape.Cross);
    }

    [Fact]
    public void ForRule_WithTheType_ALayerWithoutAMarker_TakesTheTypes()
    {
        var type = Type("Poste");
        type.MarkerShape = MarkerShape.Triangle;
        var layer = Layer("Over");
        var rule = Rule(type, layer, 1);
        var typeSwatch = LayerLegendSwatches.Default(type);

        LayerLegendSwatches.ForRule(rule, [layer], typeSwatch, type).MarkerShape.Should().Be(MarkerShape.Triangle);
        LayerLegendSwatches.ForRule(rule, [layer], typeSwatch).MarkerShape.Should().BeNull("without the type, as before");
    }

    [Fact]
    public void ForRule_TheRulesLayerShape_WinsOverTheTypes()
    {
        var type = Type("Poste");
        type.MarkerShape = MarkerShape.Triangle;
        var layer = Layer("Over");
        layer.MarkerShape = MarkerShape.Star;
        var rule = Rule(type, layer, 1);

        LayerLegendSwatches.ForRule(rule, [layer], LayerLegendSwatches.Default(type), type).MarkerShape.Should().Be(MarkerShape.Star);
    }

    [Fact]
    public void ForRule_AMissingLayer_IsTheTypesSwatch()
    {
        var type = Type("Poste");
        type.MarkerShape = MarkerShape.Triangle;
        var typeSwatch = LayerLegendSwatches.Default(type);
        var orphan = new LayerRule { Id = Guid.NewGuid(), AssetTypeId = type.Id, LayerId = Guid.NewGuid() };

        LayerLegendSwatches.ForRule(orphan, [], typeSwatch, type).Should().BeSameAs(typeSwatch);
    }

    [Fact]
    public void Overlay_AnOverridesShape_Wins_AndNoShapeInherits()
    {
        var swatch = PointSwatch(MarkerShape.Square);

        LayerLegendSwatches.Overlay(swatch, new ProjectStyleOverride { MarkerShape = MarkerShape.Star }).MarkerShape.Should().Be(MarkerShape.Star);
        LayerLegendSwatches.Overlay(swatch, new ProjectStyleOverride { Color = "#000000" }).MarkerShape.Should().Be(MarkerShape.Square);
        LayerLegendSwatches.Overlay(swatch, null).MarkerShape.Should().Be(MarkerShape.Square);
    }

    [Fact]
    public void Changes_AShapeAlone_IsAChange()
    {
        LayerLegendSwatches.Changes(new ProjectStyleOverride { MarkerShape = MarkerShape.Circle }).Should().BeTrue();
        LayerLegendSwatches.Changes(new ProjectStyleOverride()).Should().BeFalse();
    }

    [Fact]
    public void TheTree_ThePosteTriangle_AndTheOverCapacityStar()
    {
        var poste = Type("Poste");
        var ok = Layer("Ok", color: "#00ff00");
        var over = Layer("Over", color: "#ff0000");
        poste.DefaultLayerId = ok.Id;
        var okRule = Rule(poste, ok, 2, new LayerRuleCondition { Attribute = "occupancyClass", Value = "Ok" });
        var overRule = Rule(poste, over, 1, new LayerRuleCondition { Attribute = "occupancyClass", Value = "OverCapacity" });
        var scope = new ProjectLayerScope
        {
            Overrides = [new ProjectLayerOverride { LayerId = poste.Id, Visible = true, Style = new ProjectStyleOverride { MarkerShape = MarkerShape.Triangle } }],
            RuleOverrides = [new ProjectRuleOverride { AssetTypeId = poste.Id, RuleId = overRule.Id, StyleOverride = new ProjectStyleOverride { MarkerShape = MarkerShape.Star } }],
        };

        var node = BuildSingle(Source(null, [poste], [ok, over], [okRule, overRule]), scope).AssetTypes.Single();

        node.Swatch.Marker.Should().Be(MarkerShape.Triangle);
        var rules = node.Rules.ToDictionary(r => r.RuleId);
        (rules[overRule.Id].Swatch.Marker, rules[overRule.Id].Swatch.Color).Should().Be((MarkerShape.Star, "#ff0000"));
        (rules[okRule.Id].Swatch.Marker, rules[okRule.Id].Swatch.Color).Should().Be((MarkerShape.Triangle, "#00ff00"));
    }

    [Fact]
    public void TheTree_ATypesOwnShape_ReachesItsRulesWhoseLayersSetNone()
    {
        var poste = Type("Poste");
        poste.MarkerShape = MarkerShape.Diamond;
        var layer = Layer("L");
        var rule = Rule(poste, layer, 1);

        var node = BuildSingle(Source(null, [poste], [layer], [rule])).AssetTypes.Single();

        node.Swatch.Marker.Should().Be(MarkerShape.Diamond);
        node.Rules.Single().Swatch.Marker.Should().Be(MarkerShape.Diamond);
    }

    // ── SVG ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null, "pole.svg", true, MarkerShape.Icon)]
    [InlineData(null, "pole.svg", false, MarkerShape.Circle)]
    [InlineData(MarkerShape.Icon, "pole.svg", false, MarkerShape.Circle)]
    [InlineData(MarkerShape.Triangle, "pole.svg", false, MarkerShape.Triangle)]
    [InlineData(MarkerShape.Star, null, true, MarkerShape.Star)]
    [InlineData(null, null, true, MarkerShape.Circle)]
    public void PointMarker_AnIconOnlyFromAnAllowedOrigin(MarkerShape? shape, string? icon, bool allowed, MarkerShape expected) =>
        LayerLegendSwatchSvg.PointMarker(PointSwatch(shape, icon), _ => allowed).Should().Be(expected);

    [Fact]
    public void PointMarker_AsksAboutTheSwatchsIcon_OnlyForAnIcon()
    {
        var asked = new List<string?>();

        LayerLegendSwatchSvg.PointMarker(PointSwatch(MarkerShape.Triangle, "a.svg"), url => { asked.Add(url); return true; });
        LayerLegendSwatchSvg.PointMarker(PointSwatch(icon: "b.svg"), url => { asked.Add(url); return true; });

        asked.Should().Equal("b.svg");
    }

    [Fact]
    public void PointMarker_AndShapePoints_RequireTheirArguments()
    {
        FluentActions.Invoking(() => LayerLegendSwatchSvg.PointMarker(null!, _ => true)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => LayerLegendSwatchSvg.PointMarker(PointSwatch(), null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => LayerLegendSwatchSvg.ShapePoints(null!, MarkerShape.Star)).Should().Throw<ArgumentNullException>();
    }

    [Theory]
    [InlineData(MarkerShape.Square, 4)]
    [InlineData(MarkerShape.Triangle, 3)]
    [InlineData(MarkerShape.Diamond, 4)]
    [InlineData(MarkerShape.Star, 10)]
    [InlineData(MarkerShape.Cross, 12)]
    public void ShapePoints_IsAPolygonAroundTheCenter_WithinTheViewBox(MarkerShape shape, int vertices)
    {
        var points = Parse(LayerLegendSwatchSvg.ShapePoints(PointSwatch(shape, radius: 100), shape)!);

        points.Should().HaveCount(vertices);
        points.Should().OnlyContain(p => p.X >= 0 && p.X <= 24 && p.Y >= 0 && p.Y <= 24, "a radius is clamped to 9 around (12, 12)");
        points.Average(p => p.X).Should().BeApproximately(12, 1.5);
    }

    [Theory]
    [InlineData(1, 4)]
    [InlineData(6, 5.4)]
    [InlineData(50, 9)]
    public void ShapePoints_ScaleWithTheRadius_Between4And9(double radius, double expected)
    {
        var points = Parse(LayerLegendSwatchSvg.ShapePoints(PointSwatch(MarkerShape.Diamond, radius: radius), MarkerShape.Diamond)!);

        points[0].Should().Be((12d, Math.Round(12 - expected, 2)), "the diamond's top vertex is (0, -1)");
    }

    [Theory]
    [InlineData(MarkerShape.Circle)]
    [InlineData(MarkerShape.Icon)]
    public void ShapePoints_OfACircleOrAnIcon_IsNull(MarkerShape shape) =>
        LayerLegendSwatchSvg.ShapePoints(PointSwatch(shape), shape).Should().BeNull();

    // ── MarkerShapeOutlines ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Outlines_EveryBuiltInShape_HasOne_CircleAndIconNone()
    {
        MarkerShapes.All.Where(MarkerShapeOutlines.HasOutline).Should().Equal(
            MarkerShape.Square, MarkerShape.Triangle, MarkerShape.Diamond, MarkerShape.Star, MarkerShape.Cross);
        MarkerShapeOutlines.Points(MarkerShape.Circle, 0, 0, 1).Should().BeNull();
        MarkerShapeOutlines.Points(MarkerShape.Icon, 0, 0, 1).Should().BeNull();
    }

    [Fact]
    public void Outlines_TheTriangleAndStar_PointUp_YDown()
    {
        Parse(MarkerShapeOutlines.Points(MarkerShape.Triangle, 0, 0, 1)!)[0].Should().Be((0d, -1d));
        Parse(MarkerShapeOutlines.Points(MarkerShape.Star, 0, 0, 1)!)[0].Should().Be((0d, -1d));
    }

    [Fact]
    public void Outlines_TheStar_AlternatesOuterAndInnerVertices()
    {
        var star = Parse(MarkerShapeOutlines.Points(MarkerShape.Star, 0, 0, 100)!);

        star.Select((p, i) => Math.Round(Math.Sqrt((p.X * p.X) + (p.Y * p.Y)))).Should().Equal(100, 45, 100, 45, 100, 45, 100, 45, 100, 45);
    }

    [Fact]
    public void Outlines_AreInvariantCulture_RoundedToTwoDecimals()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("pt-BR");
            MarkerShapeOutlines.Points(MarkerShape.Square, 8, 8, 6.123).Should().Be("3.1,3.1 12.9,3.1 12.9,12.9 3.1,12.9");
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    private static List<(double X, double Y)> Parse(string points) =>
        [.. points.Split(' ').Select(p => p.Split(',')).Select(xy => (double.Parse(xy[0], CultureInfo.InvariantCulture), double.Parse(xy[1], CultureInfo.InvariantCulture)))];
}
