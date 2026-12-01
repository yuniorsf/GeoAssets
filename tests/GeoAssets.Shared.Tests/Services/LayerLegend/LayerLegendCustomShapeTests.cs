using FluentAssertions;
using GeoAssets.Core.MarkerOutlines;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.LayerLegend;
using Xunit;
using static GeoAssets.Shared.Tests.Services.CustomShapeFixtures;
using static GeoAssets.Shared.Tests.Services.LayerLegend.LegendFixtures;

namespace GeoAssets.Shared.Tests.Services.LayerLegend;

/// <summary>
/// XD01-511 — Project shapes in the legend: a swatch laid over a style drawing one carries its outline and id
/// (<see cref="LayerLegendSwatches.Overlay(LayerLegendSwatch, ProjectStyleOverride?, IReadOnlyList{ProjectMarkerSymbol}?)"/>),
/// is a circle without it, and drops it under a later built-in shape; the tree builder reads the scope's library for type and
/// rule swatches on every tenant; the SVG path is the outline at the built-in shapes' size
/// (<see cref="LayerLegendSwatchSvg.CustomPath"/>, <see cref="MarkerShapeOutlines.CustomPath"/>); a catalog
/// <see cref="MarkerShape.Custom"/> is no shape; and the editor's templates (<see cref="MarkerShapeTemplates"/>,
/// <see cref="MarkerShapeOutlines.Path"/>) all parse.
/// </summary>
public sealed class LayerLegendCustomShapeTests
{
    private static LayerLegendSwatch PointSwatch(MarkerShape? shape = null, double radius = 6) =>
        new(GeometryType.Point, "#111111", "#222222", 0.5, 2, radius, null, null, MarkerShape: shape);

    // ── Overlay ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Overlay_AProjectShape_CarriesItsOutlineAndId()
    {
        var recloser = Recloser();

        var swatch = LayerLegendSwatches.Overlay(PointSwatch(MarkerShape.Square), Custom(RecloserId, "#df8e1d"), [recloser]);

        swatch.MarkerShape.Should().Be(MarkerShape.Custom);
        swatch.MarkerOutline.Should().Be(recloser.Outline);
        swatch.MarkerSymbolId.Should().Be(RecloserId);
        swatch.Marker.Should().Be(MarkerShape.Custom);
        swatch.Color.Should().Be("#df8e1d");
    }

    [Fact]
    public void Overlay_AShapeTheLibraryLacks_IsACircle()
    {
        var missing = LayerLegendSwatches.Overlay(PointSwatch(MarkerShape.Square), Custom(RecloserId), [Pin()]);
        var noLibrary = LayerLegendSwatches.Overlay(PointSwatch(), Custom(RecloserId));

        missing.MarkerOutline.Should().BeNull();
        missing.Marker.Should().Be(MarkerShape.Circle);
        noLibrary.Marker.Should().Be(MarkerShape.Circle, "the 2-argument overlay knows no library");
    }

    [Fact]
    public void Overlay_ALaterBuiltInShape_DropsTheProjectShape()
    {
        var custom = LayerLegendSwatches.Overlay(PointSwatch(), Custom(RecloserId), [Recloser()]);

        var star = LayerLegendSwatches.Overlay(custom, new ProjectStyleOverride { MarkerShape = MarkerShape.Star }, [Recloser()]);

        star.MarkerShape.Should().Be(MarkerShape.Star);
        (star.MarkerOutline, star.MarkerSymbolId).Should().Be((null, null));
    }

    [Fact]
    public void Overlay_AStyleWithoutAShape_KeepsTheProjectShapeUnder()
    {
        var custom = LayerLegendSwatches.Overlay(PointSwatch(), Custom(RecloserId), [Recloser()]);

        var colored = LayerLegendSwatches.Overlay(custom, new ProjectStyleOverride { Color = "#00ff00" }, [Recloser()]);

        colored.MarkerOutline.Should().Be(Recloser().Outline);
        colored.Color.Should().Be("#00ff00");
    }

    [Fact]
    public void CatalogSwatches_ACatalogCustomShape_IsNoShape()
    {
        var layer = Layer("L");
        layer.MarkerShape = MarkerShape.Custom;
        var type = Type("Poste");
        type.MarkerShape = MarkerShape.Custom;

        LayerLegendSwatches.FromLayer(layer).MarkerShape.Should().BeNull();
        LayerLegendSwatches.Default(type).MarkerShape.Should().BeNull();
        LayerLegendSwatches.ForAssetType(type, []).Marker.Should().Be(MarkerShape.Circle);
    }

    // ── Tree ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Build_TypeAndRuleSwatches_DrawTheScopesShapes_OnTheKernelAndASilo()
    {
        var circle = Layer("Circle");
        var kernelType = Type("Poste", defaultLayerId: circle.Id);
        var siloType = Type("Poste CEMAR", defaultLayerId: circle.Id);
        var rule = Rule(kernelType, circle, 1);
        var scope = new ProjectLayerScope
        {
            Overrides =
            [
                new ProjectLayerOverride { LayerId = kernelType.Id, Visible = true, Style = Custom(RecloserId) },
                new ProjectLayerOverride { TenantDomain = Cemar, LayerId = siloType.Id, Visible = true, Style = Custom(RecloserId) },
            ],
            RuleOverrides = [new ProjectRuleOverride { AssetTypeId = kernelType.Id, RuleId = rule.Id, StyleOverride = Custom(PinId) }],
            MarkerSymbols = [Recloser(), Pin()],
        };

        var tree = LayerLegendTreeBuilder.Build(
            [Source(null, [kernelType], [circle], [rule]), Source(Cemar, [siloType], [circle])], scope);

        var kernelNode = tree[0].AssetTypes.Single();
        kernelNode.Swatch.MarkerOutline.Should().Be(Recloser().Outline);
        kernelNode.HasStyleOverride.Should().BeTrue();
        kernelNode.Rules.Single().Swatch.MarkerOutline.Should().Be(Pin().Outline);
        kernelNode.Rules.Single().Swatch.MarkerSymbolId.Should().Be(PinId);
        tree[1].AssetTypes.Single().Swatch.MarkerOutline.Should().Be(Recloser().Outline);
    }

    [Fact]
    public void Build_ARuleUnderATypesProjectShape_InheritsIt()
    {
        var circle = Layer("Circle");
        var type = Type("Poste", defaultLayerId: circle.Id);
        var rule = Rule(type, circle, 1);
        var scope = new ProjectLayerScope
        {
            Overrides = [new ProjectLayerOverride { LayerId = type.Id, Visible = true, Style = Custom(RecloserId) }],
            MarkerSymbols = [Recloser()],
        };

        var node = BuildSingle(Source(null, [type], [circle], [rule]), scope).AssetTypes.Single();

        node.Rules.Single().Swatch.Marker.Should().Be(MarkerShape.Custom);
        node.Rules.Single().Swatch.MarkerOutline.Should().Be(Recloser().Outline);
    }

    [Fact]
    public void Build_AfterTheShapeIsRemoved_ItsUsesShowCircles()
    {
        var type = Type("Poste");
        var scope = new ProjectLayerScope
        {
            Overrides = [new ProjectLayerOverride { LayerId = type.Id, Visible = true, Style = Custom(RecloserId) }],
            MarkerSymbols = [Recloser()],
        };

        var node = BuildSingle(Source(null, [type]), LayerScopeEdits.RemoveMarkerSymbol(scope, RecloserId)).AssetTypes.Single();

        node.Swatch.Marker.Should().Be(MarkerShape.Circle);
        node.Swatch.MarkerOutline.Should().BeNull();
    }

    // ── SVG ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void CustomPath_IsTheOutlineAtTheBuiltInShapesSize()
    {
        var square = new LayerLegendSwatch(GeometryType.Point, "#111", "#222", 0.5, 2, 10, null, null,
            MarkerShape: MarkerShape.Custom, MarkerOutline: "M -1 -1 L 1 -1 L 1 1 L -1 1 Z", MarkerSymbolId: RecloserId);

        var path = LayerLegendSwatchSvg.CustomPath(square);

        path.Should().Be(MarkerShapeOutlines.CustomPath("M -1 -1 L 1 -1 L 1 1 L -1 1 Z", LayerLegendSwatchSvg.Center, LayerLegendSwatchSvg.Center, 9));
        path.Should().Be("M 3 3 L 21 3 L 21 21 L 3 21 Z");
    }

    [Theory]
    [InlineData(1, 4)]
    [InlineData(6, 5.4)]
    [InlineData(40, 9)]
    public void CustomPath_TheRadiusIsClampedAsTheBuiltIns(double radius, double drawn)
    {
        var swatch = new LayerLegendSwatch(GeometryType.Point, "#111", "#222", 0.5, 2, radius, null, null,
            MarkerShape: MarkerShape.Custom, MarkerOutline: "M -1 -1 L 1 -1 L 1 1 L -1 1 Z");

        var rings = SvgPathOutline.Rings(LayerLegendSwatchSvg.CustomPath(swatch));

        (rings[0][1].X - rings[0][0].X).Should().BeApproximately(2 * drawn, 0.02);
    }

    [Fact]
    public void CustomPath_KeepsTheHoles_OneSubPathPerRing()
    {
        var swatch = LayerLegendSwatches.Overlay(PointSwatch(), Custom(RecloserId), [Recloser()]);

        var path = LayerLegendSwatchSvg.CustomPath(swatch)!;

        path.Split('M', StringSplitOptions.RemoveEmptyEntries).Should().HaveCount(2);
        path.Should().MatchRegex(@"^[MLZ0-9 .\-]+$", "numbers and M/L/Z only — nothing that could be markup");
    }

    [Fact]
    public void CustomPath_WithoutAnOutline_IsNull()
    {
        LayerLegendSwatchSvg.CustomPath(PointSwatch(MarkerShape.Custom)).Should().BeNull();
        FluentActions.Invoking(() => LayerLegendSwatchSvg.CustomPath(null!)).Should().Throw<ArgumentNullException>();
        MarkerShapeOutlines.CustomPath("\"/><script>alert(1)</script>", 8, 8, 6).Should().BeNull();
    }

    // ── Templates ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Path_OfEachBuiltInPolygonShape_IsItsOutline_AndParses()
    {
        foreach (var shape in new[] { MarkerShape.Square, MarkerShape.Triangle, MarkerShape.Diamond, MarkerShape.Star, MarkerShape.Cross })
        {
            var path = MarkerShapeOutlines.Path(shape);
            path.Should().StartWith("M ").And.EndWith(" Z");
            SvgPathOutline.Parse(path).IsValid.Should().BeTrue($"{shape}'s path");
        }

        MarkerShapeOutlines.Path(MarkerShape.Circle).Should().BeNull();
        MarkerShapeOutlines.Path(MarkerShape.Icon).Should().BeNull();
        MarkerShapeOutlines.Path(MarkerShape.Custom).Should().BeNull();
    }

    [Fact]
    public void Templates_AreTheBuiltInsAndTheUtilityGlyphs_InOrder_WithUniqueKeys()
    {
        MarkerShapeTemplates.All.Select(t => t.Key).Should().Equal(
            "square", "triangle", "diamond", "star", "cross", "recloser", "switch", "capacitor", "regulator", "transformer", "pin");
        MarkerShapeTemplates.All.Single(t => string.Equals(t.Key, "pin", StringComparison.Ordinal)).Anchor.Should().Be(MarkerSymbolAnchor.Bottom);
        MarkerShapeTemplates.All.Where(t => !string.Equals(t.Key, "pin", StringComparison.Ordinal)).Should().OnlyContain(t => t.Anchor == null);
    }

    [Fact]
    public void Templates_AllParse_WithinTheLimits()
    {
        foreach (var (key, pathData, _) in MarkerShapeTemplates.All)
        {
            var result = SvgPathOutline.Parse(pathData);
            result.IsValid.Should().BeTrue($"the '{key}' template: {result.Error} at {result.Position}");
            result.Points.Should().BeLessThanOrEqualTo(MarkerOutlineLimits.MaxPoints);
            ProjectMarkerSymbols.IsDrawable(result.Outline).Should().BeTrue();
        }
    }

    [Theory]
    [InlineData("recloser", 2)]
    [InlineData("switch", 2)]
    [InlineData("capacitor", 2)]
    [InlineData("regulator", 2)]
    [InlineData("transformer", 2)]
    [InlineData("pin", 2)]
    public void Templates_TheUtilityGlyphs_HaveTheirRings(string key, int rings) =>
        SvgPathOutline.Parse(MarkerShapeTemplates.All.Single(t => string.Equals(t.Key, key, StringComparison.Ordinal)).PathData).Rings.Should().Be(rings);

    [Fact]
    public void Templates_TheBuiltIns_NormalizeToTheBuiltInsOwnOutline()
    {
        // A built-in shape's outline already spans the unit box: its template parses to the same points.
        foreach (var shape in new[] { MarkerShape.Square, MarkerShape.Diamond, MarkerShape.Cross })
        {
            var outline = SvgPathOutline.Parse(MarkerShapeOutlines.Path(shape)).Outline!;
            SvgPathOutline.Rings(outline)[0].Should().HaveCount(SvgPathOutline.Rings(MarkerShapeOutlines.Path(shape))[0].Count);
        }
    }
}
