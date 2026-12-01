using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Services.LayerLegend;
using Xunit;
using static GeoAssets.Shared.Tests.Services.LayerLegend.LegendFixtures;

namespace GeoAssets.Shared.Tests.Services.LayerLegend;

/// <summary>
/// XD01-504 — <see cref="LayerLegendSwatches"/>: the effective style is the layer's (else the asset type's default — its
/// color, 3 px, radius 8, 35 % fill), then the asset type's override, then the rule's, then a class's color and graduated size.
/// </summary>
public sealed class LayerLegendSwatchesTests
{
    private static LayerLegendSwatch Base() => new(GeometryType.Point, "#111111", "#222222", 0.5, 2, 6, "4 2", "icon.png", 1, 2, 3, 30, "bearing");

    [Fact]
    public void Default_IsTheTypesColorThreePxRadiusEight35PercentFill()
    {
        var type = Type("Pole", GeometryType.LineString, "#abcdef");

        var swatch = LayerLegendSwatches.Default(type);

        swatch.Should().Be(new LayerLegendSwatch(GeometryType.LineString, "#abcdef", "#abcdef", 0.35, 3, 8, null, null));
    }

    [Fact]
    public void FromLayer_CopiesTheLayer_BlankDashAndIconAreNone()
    {
        var layer = Layer("L", GeometryType.Polygon);
        layer.DashArray = "  ";
        layer.IconUrl = "";

        var swatch = LayerLegendSwatches.FromLayer(layer);

        swatch.Should().Be(new LayerLegendSwatch(GeometryType.Polygon, "#aa0000", "#bb0000", 0.5, 2, 6, null, null));
    }

    [Fact]
    public void ForAssetType_DefaultLayer_TakesTheLayersStyleAndTheTypesGeometry()
    {
        var layer = Layer("L", GeometryType.Polygon);
        var type = Type("Pole", GeometryType.Point, defaultLayerId: layer.Id);

        var swatch = LayerLegendSwatches.ForAssetType(type, [Layer("Other"), layer]);

        swatch.Color.Should().Be("#aa0000");
        swatch.Weight.Should().Be(2);
        swatch.Geometry.Should().Be(GeometryType.Point);
    }

    [Fact]
    public void ForAssetType_TypeWithoutGeometry_KeepsTheLayersGeometry()
    {
        var layer = Layer("L", GeometryType.LineString);
        var type = Type("Any", geometry: null, defaultLayerId: layer.Id);

        LayerLegendSwatches.ForAssetType(type, [layer]).Geometry.Should().Be(GeometryType.LineString);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ForAssetType_NoOrMissingDefaultLayer_IsTheDefault(bool dangling)
    {
        var type = Type("Pole", defaultLayerId: dangling ? Guid.NewGuid() : null);

        LayerLegendSwatches.ForAssetType(type, [Layer("Unrelated")]).Should().Be(LayerLegendSwatches.Default(type));
    }

    [Fact]
    public void ForRule_ItsLayer_ElseTheTypesSwatch()
    {
        var type = Type("Pole");
        var layer = Layer("Rule", GeometryType.Point, "#0000aa");
        var typeSwatch = LayerLegendSwatches.Default(type);

        LayerLegendSwatches.ForRule(Rule(type, layer, 0), [layer], typeSwatch).Color.Should().Be("#0000aa");
        LayerLegendSwatches.ForRule(new LayerRule { LayerId = Guid.NewGuid() }, [layer], typeSwatch).Should().BeSameAs(typeSwatch);
    }

    [Fact]
    public void Overlay_NullStyle_ReturnsTheSwatch()
    {
        var swatch = Base();

        LayerLegendSwatches.Overlay(swatch, null).Should().BeSameAs(swatch);
    }

    [Fact]
    public void Overlay_EmptyStyle_ChangesNothing()
    {
        LayerLegendSwatches.Overlay(Base(), new ProjectStyleOverride()).Should().Be(Base());
    }

    [Fact]
    public void Overlay_LaysEverySetMemberOver()
    {
        var style = new ProjectStyleOverride
        {
            Color = "#aaaaaa", FillColor = "#bbbbbb", FillOpacity = 0.9, Weight = 7, Radius = 11, DashArray = "1 1",
            IconUrl = "other.png", OffsetX = -3, OffsetY = 5, LineOffset = 2, RotationAngle = 90, RotationField = "azimuth",
        };

        LayerLegendSwatches.Overlay(Base(), style).Should().Be(
            new LayerLegendSwatch(GeometryType.Point, "#aaaaaa", "#bbbbbb", 0.9, 7, 11, "1 1", "other.png", -3, 5, 2, 90, "azimuth"));
    }

    [Fact]
    public void Overlay_BlankStrings_KeepTheBase_ButABlankDashArrayMakesItSolid()
    {
        var style = new ProjectStyleOverride { Color = " ", FillColor = "", IconUrl = " ", RotationField = "", DashArray = "" };

        var result = LayerLegendSwatches.Overlay(Base(), style);

        result.Color.Should().Be("#111111");
        result.FillColor.Should().Be("#222222");
        result.IconUrl.Should().Be("icon.png");
        result.RotationField.Should().Be("bearing");
        result.DashArray.Should().BeNull();
    }

    [Fact]
    public void ForClass_TakesTheClassColor_AndGraduatesTheRadiusOverTheClasses()
    {
        var scheme = Scheme(null, Guid.NewGuid(), ("a", "#000001"), ("b", "#000002"), ("c", "#000003"));
        scheme.MinSize = 4;
        scheme.MaxSize = 10;

        var swatches = Enumerable.Range(0, 3).Select(i => LayerLegendSwatches.ForClass(Base(), scheme, i)).ToList();

        swatches.Select(s => s.Color).Should().Equal("#000001", "#000002", "#000003");
        swatches.Select(s => s.FillColor).Should().Equal("#000001", "#000002", "#000003");
        swatches.Select(s => s.Radius).Should().Equal(4, 7, 10);
        swatches[0].Weight.Should().Be(2, "the rest of the style stays");
    }

    [Fact]
    public void ForClass_BlankColorAndNoSizeRange_KeepTheSwatch()
    {
        var scheme = Scheme(null, Guid.NewGuid(), ("a", " "));
        scheme.MinSize = 5;

        var swatch = LayerLegendSwatches.ForClass(Base(), scheme, 0);

        swatch.Color.Should().Be("#111111");
        swatch.FillColor.Should().Be("#222222");
        swatch.Radius.Should().Be(6, "a scheme without MaxSize has no size range");
    }

    [Fact]
    public void GraduatedSize_OneClass_IsTheMinimum()
    {
        var scheme = Scheme(null, Guid.NewGuid(), ("only", "#000000"));
        scheme.MinSize = 3;
        scheme.MaxSize = 9;

        LayerLegendSwatches.GraduatedSize(scheme, 0).Should().Be(3);
    }

    [Fact]
    public void GraduatedSize_NoRange_IsNull()
    {
        var scheme = Scheme(null, Guid.NewGuid(), ("a", "#000000"), ("b", "#000000"));
        scheme.MaxSize = 9;

        LayerLegendSwatches.GraduatedSize(scheme, 1).Should().BeNull();
    }

    [Fact]
    public void Changes_NullOrEmpty_IsFalse()
    {
        LayerLegendSwatches.Changes(null).Should().BeFalse();
        LayerLegendSwatches.Changes(new ProjectStyleOverride()).Should().BeFalse();
    }

    public static TheoryData<ProjectStyleOverride> SingleMemberStyles() =>
    [
        new ProjectStyleOverride { Color = "#000000" },
        new ProjectStyleOverride { FillColor = "#000000" },
        new ProjectStyleOverride { FillOpacity = 0 },
        new ProjectStyleOverride { Weight = 1 },
        new ProjectStyleOverride { Radius = 1 },
        new ProjectStyleOverride { DashArray = "" },
        new ProjectStyleOverride { IconUrl = "x" },
        new ProjectStyleOverride { OffsetX = 0 },
        new ProjectStyleOverride { OffsetY = 0 },
        new ProjectStyleOverride { LineOffset = 0 },
        new ProjectStyleOverride { RotationAngle = 0 },
        new ProjectStyleOverride { RotationField = "f" },
    ];

    [Theory]
    [MemberData(nameof(SingleMemberStyles))]
    public void Changes_AnySetMember_IsTrue(ProjectStyleOverride style) =>
        LayerLegendSwatches.Changes(style).Should().BeTrue();

    [Fact]
    public void Swatch_HasOffsetAndHasRotation()
    {
        var plain = new LayerLegendSwatch(GeometryType.Point, "#0", "#0", 1, 1, 1, null, null);

        plain.HasOffset.Should().BeFalse();
        plain.HasRotation.Should().BeFalse();
        (plain with { OffsetX = 0, OffsetY = 0, LineOffset = 0, RotationAngle = 0, RotationField = " " }).HasOffset.Should().BeFalse();
        (plain with { OffsetY = -1 }).HasOffset.Should().BeTrue();
        (plain with { LineOffset = 2 }).HasOffset.Should().BeTrue();
        (plain with { RotationAngle = 15 }).HasRotation.Should().BeTrue();
        (plain with { RotationField = "azimuth" }).HasRotation.Should().BeTrue();
        (plain with { RotationField = " " }).HasRotation.Should().BeFalse();
    }
}
