using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.LayerScope;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerScope;

/// <summary>
/// XD01-509 — the point marker under <see cref="ProjectLayerScopeStyles"/>: shape and icon resolve member by member, asset
/// type → catalog layer (the feature's <c>layerId</c>, else the matched rule's, else the default) → Project type override →
/// Project rule override; an asset type with a marker of its own is styled even when nothing else styles it; and a type
/// without one resolves exactly as before (<c>null</c>, or the layer's style with no shape).
/// </summary>
public sealed class ProjectLayerScopeStylesMarkerTests
{
    private static readonly Guid TypeId = Guid.NewGuid();

    private static AssetType Type(MarkerShape? shape = null, string icon = "", Guid? defaultLayer = null) =>
        new() { Id = TypeId, Color = "#aa0000", MarkerShape = shape, IconUrl = icon, DefaultLayerId = defaultLayer };

    private static Layer Layer(MarkerShape? shape = null, string icon = "", string color = "#00aa00") =>
        new() { Id = Guid.NewGuid(), Color = color, FillColor = color, Radius = 6, Weight = 2, FillOpacity = 0.5, MarkerShape = shape, IconUrl = icon };

    private static LayerRule Rule(Layer layer, int priority, string value) => new()
    {
        Id = Guid.NewGuid(),
        AssetTypeId = TypeId,
        LayerId = layer.Id,
        Priority = priority,
        Conditions = [new LayerRuleCondition { Attribute = "occupancyClass", Operator = LayerRuleOperator.Equals, Value = value }],
    };

    private static GeoFeature Feature(string? occupancy = null, Guid? layerId = null)
    {
        var feature = new GeoFeature { Id = "f1", Properties = { AssetTypeId = TypeId.ToString(), LayerId = layerId?.ToString() ?? string.Empty } };
        if (occupancy is not null) feature.Properties.CustomAttributes["occupancyClass"] = occupancy;
        return feature;
    }

    private static TenantLayerScope Scope(ProjectStyleOverride? typeStyle = null, LayerRule? rule = null, ProjectStyleOverride? ruleStyle = null) =>
        TenantLayerScope.For(new ProjectLayerScope
        {
            Overrides = typeStyle is null ? [] : [new ProjectLayerOverride { LayerId = TypeId, Visible = true, Style = typeStyle }],
            RuleOverrides = rule is null ? [] : [new ProjectRuleOverride { AssetTypeId = TypeId, RuleId = rule.Id, StyleOverride = ruleStyle }],
        }, tenantDomain: null)!;

    private static MarkerShape Drawn(LayerStyleOptions? style) => MarkerShapes.Effective(style?.MarkerShape, style?.IconUrl);

    // ── ToJsStyle / HasOwnMarker ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void ToJsStyle_OfALayer_CarriesItsShape()
    {
        var layer = Layer(MarkerShape.Diamond);

        ProjectLayerScopeStyles.ToJsStyle(layer).MarkerShape.Should().Be(MarkerShape.Diamond);
        ProjectLayerScopeStyles.ToJsStyle(Layer()).MarkerShape.Should().BeNull();
    }

    [Fact]
    public void ToJsStyle_WithTheType_ALayerWithoutAShapeOrIcon_TakesTheTypes()
    {
        var style = ProjectLayerScopeStyles.ToJsStyle(Layer(), Type(MarkerShape.Icon, "type.png"));

        style.MarkerShape.Should().Be(MarkerShape.Icon);
        style.IconUrl.Should().Be("type.png");
        style.Color.Should().Be("#00aa00", "everything else is the layer's");
    }

    [Fact]
    public void ToJsStyle_WithTheType_TheLayersOwnShapeAndIcon_Win()
    {
        var style = ProjectLayerScopeStyles.ToJsStyle(Layer(MarkerShape.Star, "layer.png"), Type(MarkerShape.Triangle, "type.png"));

        style.MarkerShape.Should().Be(MarkerShape.Star);
        style.IconUrl.Should().Be("layer.png");
    }

    [Fact]
    public void ToJsStyle_WithTheType_ShapeAndIconResolveSeparately()
    {
        var style = ProjectLayerScopeStyles.ToJsStyle(Layer(MarkerShape.Icon), Type(MarkerShape.Triangle, "type.png"));

        style.MarkerShape.Should().Be(MarkerShape.Icon, "the layer's shape");
        style.IconUrl.Should().Be("type.png", "the layer has no icon, so the type's");
    }

    [Fact]
    public void ToJsStyle_WithANullType_Throws() =>
        FluentActions.Invoking(() => ProjectLayerScopeStyles.ToJsStyle(Layer(), null!)).Should().Throw<ArgumentNullException>();

    [Theory]
    [InlineData(null, "", false)]
    [InlineData(MarkerShape.Circle, "", false)]
    [InlineData(MarkerShape.Circle, "x.png", false)]
    [InlineData(MarkerShape.Icon, "", false)]
    [InlineData(MarkerShape.Icon, "x.png", true)]
    [InlineData(null, "x.png", true)]
    [InlineData(MarkerShape.Triangle, "", true)]
    [InlineData(MarkerShape.Cross, "", true)]
    public void HasOwnMarker_IsWhetherTheTypesEffectiveMarkerIsntACircle(MarkerShape? shape, string icon, bool expected) =>
        ProjectLayerScopeStyles.HasOwnMarker(Type(shape, icon)).Should().Be(expected);

    // ── Without a scope ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void NoScope_NoLayer_ACircleType_IsUnstyled_AsBefore() =>
        ProjectLayerScopeStyles.Resolve(Feature(), Type(), [], [], scope: null).Should().BeNull();

    [Fact]
    public void NoScope_NoLayer_ATypeWithItsOwnShape_IsDrawnAsItsDefaultStyle_WithThatShape()
    {
        var style = ProjectLayerScopeStyles.Resolve(Feature(), Type(MarkerShape.Triangle), [], [], scope: null);

        style.Should().Be(new LayerStyleOptions("#aa0000", 3, 8, "#aa0000", 0.35, DashArray: null, IconUrl: null, MarkerShape: MarkerShape.Triangle));
    }

    [Fact]
    public void NoScope_NoLayer_ATypeWithAnIcon_IsDrawnAsThatIcon()
    {
        var style = ProjectLayerScopeStyles.Resolve(Feature(), Type(icon: " /icons/pole.svg "), [], [], scope: null)!;

        style.IconUrl.Should().Be("/icons/pole.svg");
        Drawn(style).Should().Be(MarkerShape.Icon);
    }

    [Fact]
    public void NoScope_TheDefaultLayer_WithoutAShape_TakesTheTypes()
    {
        var layer = Layer();

        var style = ProjectLayerScopeStyles.Resolve(Feature(), Type(MarkerShape.Triangle, defaultLayer: layer.Id), [layer], [], scope: null)!;

        style.MarkerShape.Should().Be(MarkerShape.Triangle);
        style.Color.Should().Be("#00aa00");
    }

    [Fact]
    public void NoScope_AMatchedRulesLayer_SetsTheShape_OverTheTypes()
    {
        var star = Layer(MarkerShape.Star, color: "#ffff00");
        var rule = Rule(star, 1, "OverCapacity");

        var matched = ProjectLayerScopeStyles.Resolve(Feature("OverCapacity"), Type(MarkerShape.Triangle), [star], [rule], scope: null)!;
        var unmatched = ProjectLayerScopeStyles.Resolve(Feature("Ok"), Type(MarkerShape.Triangle), [star], [rule], scope: null)!;

        matched.MarkerShape.Should().Be(MarkerShape.Star);
        matched.Color.Should().Be("#ffff00");
        unmatched.MarkerShape.Should().Be(MarkerShape.Triangle, "no rule matches, so the type's own marker");
    }

    [Fact]
    public void NoScope_TheFeaturesOwnLayer_WinsOverTheMatchedRule()
    {
        var diamond = Layer(MarkerShape.Diamond);
        var star = Layer(MarkerShape.Star);
        var rule = Rule(star, 1, "OverCapacity");

        var style = ProjectLayerScopeStyles.Resolve(Feature("OverCapacity", diamond.Id), Type(), [diamond, star], [rule], scope: null)!;

        style.MarkerShape.Should().Be(MarkerShape.Diamond);
    }

    // ── Under a scope: type override, then rule override ──────────────────────────────────────────────────────

    [Fact]
    public void Scope_TheTypeOverridesShape_LaysOverTheLayers()
    {
        var layer = Layer(MarkerShape.Square);

        var style = ProjectLayerScopeStyles.Resolve(
            Feature(), Type(defaultLayer: layer.Id), [layer], [], Scope(new ProjectStyleOverride { MarkerShape = MarkerShape.Triangle }))!;

        style.MarkerShape.Should().Be(MarkerShape.Triangle);
        style.Color.Should().Be("#00aa00");
    }

    [Fact]
    public void Scope_ATypeOverrideWithoutAShape_KeepsTheResolvedOne()
    {
        var layer = Layer(MarkerShape.Square);

        var style = ProjectLayerScopeStyles.Resolve(
            Feature(), Type(defaultLayer: layer.Id), [layer], [], Scope(new ProjectStyleOverride { Color = "#123456" }))!;

        style.MarkerShape.Should().Be(MarkerShape.Square);
        style.Color.Should().Be("#123456");
    }

    [Fact]
    public void Scope_TheAcceptanceCase_PosteTriangle_OverCapacityStar_EachRulesColor()
    {
        var okLayer = Layer(color: "#00ff00");
        var overLayer = Layer(color: "#ff0000");
        var okRule = Rule(okLayer, 2, "Ok");
        var overRule = Rule(overLayer, 1, "OverCapacity");
        var scope = Scope(new ProjectStyleOverride { MarkerShape = MarkerShape.Triangle }, overRule, new ProjectStyleOverride { MarkerShape = MarkerShape.Star });
        var type = Type();

        var over = ProjectLayerScopeStyles.Resolve(Feature("OverCapacity"), type, [okLayer, overLayer], [okRule, overRule], scope)!;
        var ok = ProjectLayerScopeStyles.Resolve(Feature("Ok"), type, [okLayer, overLayer], [okRule, overRule], scope)!;
        var none = ProjectLayerScopeStyles.Resolve(Feature("Unknown"), type, [okLayer, overLayer], [okRule, overRule], scope)!;

        (over.MarkerShape, over.Color).Should().Be((MarkerShape.Star, "#ff0000"));
        (ok.MarkerShape, ok.Color).Should().Be((MarkerShape.Triangle, "#00ff00"));
        (none.MarkerShape, none.Color).Should().Be((MarkerShape.Triangle, "#aa0000"), "the type's default style under its override");
    }

    [Fact]
    public void Scope_TheRuleOverride_WinsOverTheTypeOverride_AndTheRulesLayer()
    {
        var layer = Layer(MarkerShape.Cross);
        var rule = Rule(layer, 1, "OverCapacity");
        var scope = Scope(new ProjectStyleOverride { MarkerShape = MarkerShape.Triangle }, rule, new ProjectStyleOverride { MarkerShape = MarkerShape.Star });

        ProjectLayerScopeStyles.Resolve(Feature("OverCapacity"), Type(MarkerShape.Diamond), [layer], [rule], scope)!
            .MarkerShape.Should().Be(MarkerShape.Star);
    }

    [Fact]
    public void Scope_ShapeAndIcon_OverrideSeparately()
    {
        var layer = Layer(icon: "layer.png");
        var rule = Rule(layer, 1, "OverCapacity");
        var scope = Scope(new ProjectStyleOverride { MarkerShape = MarkerShape.Icon }, rule, new ProjectStyleOverride { IconUrl = "rule.png" });

        var matched = ProjectLayerScopeStyles.Resolve(Feature("OverCapacity"), Type(), [layer], [rule], scope)!;

        matched.MarkerShape.Should().Be(MarkerShape.Icon, "the type override's shape");
        matched.IconUrl.Should().Be("rule.png", "the rule override's icon");
        Drawn(matched).Should().Be(MarkerShape.Icon);
    }

    [Fact]
    public void Scope_AnIconOverride_WithoutAnyIconUrl_DrawsACircle()
    {
        var style = ProjectLayerScopeStyles.Resolve(Feature(), Type(), [], [], Scope(new ProjectStyleOverride { MarkerShape = MarkerShape.Icon }))!;

        style.MarkerShape.Should().Be(MarkerShape.Icon);
        style.IconUrl.Should().BeNull();
        Drawn(style).Should().Be(MarkerShape.Circle);
    }

    [Fact]
    public void Scope_ThatSaysNothingOfTheType_ATypeWithItsOwnShape_IsStillDrawnAsIt()
    {
        var other = TenantLayerScope.For(new ProjectLayerScope
        {
            Overrides = [new ProjectLayerOverride { LayerId = Guid.NewGuid(), Visible = false }],
        }, tenantDomain: null)!;

        ProjectLayerScopeStyles.Resolve(Feature(), Type(MarkerShape.Star), [], [], other)!.MarkerShape.Should().Be(MarkerShape.Star);
        ProjectLayerScopeStyles.Resolve(Feature(), Type(), [], [], other).Should().BeNull();
    }

    [Fact]
    public void Scope_RotationAndOffset_ApplyToAShapedMarker()
    {
        var style = ProjectLayerScopeStyles.Resolve(
            Feature(), Type(MarkerShape.Triangle), [], [],
            Scope(new ProjectStyleOverride { OffsetX = 2, OffsetY = -3, RotationAngle = 45 }))!;

        style.MarkerShape.Should().Be(MarkerShape.Triangle);
        (style.OffsetX, style.OffsetY, style.Rotation).Should().Be((2d, -3d, 45d));
    }

    [Fact]
    public void Scope_AClassColorAndGraduatedSize_ApplyToAShapedMarker()
    {
        var scope = TenantLayerScope.For(new ProjectLayerScope
        {
            Classifications =
            [
                new ProjectClassificationScheme
                {
                    AssetTypeId = TypeId, FieldName = "occupancyClass", Method = ProjectClassificationMethod.UniqueValues,
                    MinSize = 4, MaxSize = 12,
                    Classes =
                    [
                        new ProjectClassificationClass { Value = "Ok", Color = "#111111" },
                        new ProjectClassificationClass { Value = "OverCapacity", Color = "#222222" },
                    ],
                },
            ],
        }, tenantDomain: null)!;

        var style = ProjectLayerScopeStyles.Resolve(Feature("OverCapacity"), Type(MarkerShape.Diamond), [], [], scope)!;

        style.MarkerShape.Should().Be(MarkerShape.Diamond);
        style.Color.Should().Be("#222222");
        style.Radius.Should().Be(12);
    }

    [Fact]
    public void Scope_SelectableFalse_KeepsTheShape_ButIsNotInteractive()
    {
        var scope = TenantLayerScope.For(new ProjectLayerScope
        {
            Overrides =
            [
                new ProjectLayerOverride
                {
                    LayerId = TypeId, Visible = true, Selectable = false, Style = new ProjectStyleOverride { MarkerShape = MarkerShape.Star },
                },
            ],
        }, tenantDomain: null)!;

        var style = ProjectLayerScopeStyles.Resolve(Feature(), Type(), [], [], scope)!;

        style.MarkerShape.Should().Be(MarkerShape.Star);
        style.Interactive.Should().BeFalse();
    }
}
