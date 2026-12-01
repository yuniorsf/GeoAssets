using System.Globalization;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.LayerScope;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerScope;

/// <summary>
/// XD01-503 — <see cref="ProjectLayerScopeStyles"/>: a feature's style under an open Project's layer scope, layered
/// layer → asset type override → matched rule override → class, with its hidden/interactive flags.
/// </summary>
public sealed class ProjectLayerScopeStylesTests
{
    private static readonly AssetType Type = new() { Id = Guid.NewGuid(), Color = "#aa0000" };

    private static readonly Layer TypeLayer = new()
    {
        Color = "#00aa00", Weight = 2, Radius = 6, FillColor = "#00bb00", FillOpacity = 0.2, DashArray = "4 2", IconUrl = "pole.svg",
    };

    private static GeoFeature Feature(params (string Key, string Value)[] attributes)
    {
        var feature = new GeoFeature { Id = "f1", Properties = { AssetTypeId = Type.Id.ToString() } };
        foreach (var (key, value) in attributes)
            feature.Properties.CustomAttributes[key] = value;
        return feature;
    }

    private static AssetType TypeWithDefaultLayer() => new() { Id = Type.Id, Color = Type.Color, DefaultLayerId = TypeLayer.Id };

    private static LayerRule Rule(Layer layer, int priority, string attribute, string value) => new()
    {
        AssetTypeId = Type.Id,
        LayerId = layer.Id,
        Priority = priority,
        Conditions = [new LayerRuleCondition { Attribute = attribute, Operator = LayerRuleOperator.Equals, Value = value }],
    };

    private static ProjectLayerOverride TypeOverride(ProjectStyleOverride? style = null, bool visible = true, bool selectable = true) =>
        new() { LayerId = Type.Id, Visible = visible, Selectable = selectable, Style = style };

    private static TenantLayerScope Scope(
        ProjectLayerOverride? layer = null, ProjectRuleOverride[]? rules = null, ProjectClassificationScheme? scheme = null) =>
        TenantLayerScope.For(new ProjectLayerScope
        {
            Overrides = layer is null ? [] : [layer],
            RuleOverrides = [.. rules ?? []],
            Classifications = scheme is null ? [] : [scheme],
        }, tenantDomain: null)!;

    private static ProjectClassificationScheme RangeScheme(double? minSize = null, double? maxSize = null) => new()
    {
        AssetTypeId = Type.Id,
        FieldName = "v",
        Method = ProjectClassificationMethod.EqualInterval,
        MinSize = minSize,
        MaxSize = maxSize,
        Classes =
        [
            new ProjectClassificationClass { Min = 0, Max = 10, Color = "#111111" },
            new ProjectClassificationClass { Min = 10, Max = 20, Color = "#222222" },
            new ProjectClassificationClass { Min = 20, Max = 30, Color = "#333333" },
        ],
    };

    private static ProjectClassificationScheme UniqueScheme() => new()
    {
        AssetTypeId = Type.Id,
        FieldName = "v",
        Method = ProjectClassificationMethod.UniqueValues,
        Classes =
        [
            new ProjectClassificationClass { Value = "A", Color = "#a0a0a0" },
            new ProjectClassificationClass { Value = "b", Color = "#b0b0b0" },
            new ProjectClassificationClass { Value = "", Color = "#c0c0c0" },
            new ProjectClassificationClass { Value = null, Color = "#d0d0d0" },
        ],
    };

    // ── Without a scope: LayerResolver, as before ──────────────────────────────────────────────────────────────

    [Fact]
    public void Resolve_NoScope_IsTheResolvedLayersStyle()
    {
        var style = ProjectLayerScopeStyles.Resolve(Feature(), TypeWithDefaultLayer(), [TypeLayer], [], scope: null);

        style.Should().Be(new LayerStyleOptions("#00aa00", 2, 6, "#00bb00", 0.2, "4 2", "pole.svg"));
        style!.Hidden.Should().BeFalse();
        style.Interactive.Should().BeTrue();
    }

    [Fact]
    public void Resolve_NoScope_NoLayer_IsNull() =>
        ProjectLayerScopeStyles.Resolve(Feature(), Type, [], [], scope: null).Should().BeNull();

    [Fact]
    public void Resolve_AScopeThatSaysNothingOfTheType_NoLayer_IsNull()
    {
        var otherType = new ProjectLayerOverride { LayerId = Guid.NewGuid(), Visible = false };

        ProjectLayerScopeStyles.Resolve(Feature(), Type, [], [], Scope(otherType)).Should().BeNull();
    }

    [Fact]
    public void Resolve_AScopeThatSaysNothingOfTheType_WithALayer_IsTheLayersStyle()
    {
        var otherType = new ProjectLayerOverride { LayerId = Guid.NewGuid(), Visible = false };

        ProjectLayerScopeStyles.Resolve(Feature(), TypeWithDefaultLayer(), [TypeLayer], [], Scope(otherType))
            .Should().Be(ProjectLayerScopeStyles.ToJsStyle(TypeLayer));
    }

    // ── Layering ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Resolve_TypeOverrideWithoutALayer_StartsFromTheAssetTypesDefaultStyle()
    {
        var style = ProjectLayerScopeStyles.Resolve(Feature(), Type, [], [], Scope(TypeOverride()));

        style.Should().Be(new LayerStyleOptions("#aa0000", 3, 8, "#aa0000", 0.35, DashArray: null, IconUrl: null));
    }

    [Fact]
    public void Resolve_TypeOverride_OverlaysTheLayersStyle_FieldByField()
    {
        var o = new ProjectStyleOverride { Color = "#ff0000", Weight = 5, OffsetX = 1, OffsetY = -2 };

        var style = ProjectLayerScopeStyles.Resolve(Feature(), TypeWithDefaultLayer(), [TypeLayer], [], Scope(TypeOverride(o)))!;

        style.Should().Be(new LayerStyleOptions("#ff0000", 5, 6, "#00bb00", 0.2, "4 2", "pole.svg", OffsetX: 1, OffsetY: -2));
    }

    [Fact]
    public void Resolve_BlankOverrideStrings_KeepTheValue_ButAnEmptyDashArrayClearsIt()
    {
        var o = new ProjectStyleOverride { Color = "  ", FillColor = "", IconUrl = " ", DashArray = "" };

        var style = ProjectLayerScopeStyles.Resolve(Feature(), TypeWithDefaultLayer(), [TypeLayer], [], Scope(TypeOverride(o)))!;

        style.Color.Should().Be("#00aa00");
        style.FillColor.Should().Be("#00bb00");
        style.IconUrl.Should().Be("pole.svg");
        style.DashArray.Should().BeNull("a set but empty dash array draws a solid line");
    }

    [Fact]
    public void Resolve_LayersTypeOverride_ThenTheMatchedRulesOverride_ThenTheClassColor()
    {
        var ruleLayer = new Layer { Color = "#0000aa", FillColor = "#0000bb", Weight = 1, Radius = 4, FillOpacity = 0.5 };
        var rule = Rule(ruleLayer, 1, "kind", "pole");
        var typeOverride = TypeOverride(new ProjectStyleOverride { Color = "#ff0000", Weight = 5, Radius = 9 });
        var ruleOverride = new ProjectRuleOverride
        {
            AssetTypeId = Type.Id, RuleId = rule.Id, StyleOverride = new ProjectStyleOverride { Color = "#00ff00", FillOpacity = 0.9 },
        };
        var scope = Scope(typeOverride, [ruleOverride], RangeScheme());
        var type = TypeWithDefaultLayer();
        IReadOnlyList<Layer> layers = [TypeLayer, ruleLayer];

        var classified = ProjectLayerScopeStyles.Resolve(Feature(("kind", "pole"), ("v", "15")), type, layers, [rule], scope)!;
        classified.Should().Be(new LayerStyleOptions("#222222", 5, 9, "#222222", 0.9, null, null),
            "the rule's layer, then the type's weight and radius, the rule's opacity, the class's color");

        var ruled = ProjectLayerScopeStyles.Resolve(Feature(("kind", "pole")), type, layers, [rule], scope)!;
        ruled.Should().Be(new LayerStyleOptions("#00ff00", 5, 9, "#0000bb", 0.9, null, null));

        var typed = ProjectLayerScopeStyles.Resolve(Feature(("kind", "tower")), type, layers, [rule], scope)!;
        typed.Should().Be(new LayerStyleOptions("#ff0000", 5, 9, "#00bb00", 0.2, "4 2", "pole.svg"));
    }

    [Fact]
    public void Resolve_ARuleOverrideOnlyAppliesToItsRulesFeatures()
    {
        var ruleLayer = new Layer();
        var rule = Rule(ruleLayer, 1, "kind", "pole");
        var ruleOverride = new ProjectRuleOverride { AssetTypeId = Type.Id, RuleId = rule.Id, StyleOverride = new ProjectStyleOverride { Color = "#00ff00" } };

        ProjectLayerScopeStyles.Resolve(Feature(("kind", "tower")), Type, [ruleLayer], [rule], Scope(rules: [ruleOverride]))
            .Should().BeNull("nothing styles a feature no rule, layer or class takes");
        ProjectLayerScopeStyles.Resolve(Feature(("kind", "pole")), Type, [ruleLayer], [rule], Scope(rules: [ruleOverride]))!
            .Color.Should().Be("#00ff00");
    }

    [Fact]
    public void Resolve_ARuleOverrideOfARuleWhoseLayerIsGone_StillStylesItsFeatures_FromTheTypeDefault()
    {
        var rule = Rule(new Layer(), 1, "kind", "pole");
        var ruleOverride = new ProjectRuleOverride { AssetTypeId = Type.Id, RuleId = rule.Id, StyleOverride = new ProjectStyleOverride { Weight = 7 } };

        var style = ProjectLayerScopeStyles.Resolve(Feature(("kind", "pole")), Type, [], [rule], Scope(rules: [ruleOverride]))!;

        style.Should().Be(new LayerStyleOptions("#aa0000", 7, 8, "#aa0000", 0.35, null, null));
    }

    [Fact]
    public void Resolve_PriorityOverride_ReordersBothTheLayerAndTheRuleTheFeatureTakes()
    {
        var firstLayer = new Layer { Color = "#111111" };
        var secondLayer = new Layer { Color = "#222222" };
        var first = Rule(firstLayer, 1, "kind", "pole");
        var second = Rule(secondLayer, 2, "kind", "pole");
        var promoteSecond = new ProjectRuleOverride
        {
            AssetTypeId = Type.Id, RuleId = second.Id, PriorityOverride = 0, StyleOverride = new ProjectStyleOverride { Weight = 9 },
        };
        var firstsStyle = new ProjectRuleOverride
        {
            AssetTypeId = Type.Id, RuleId = first.Id, StyleOverride = new ProjectStyleOverride { Weight = 4 },
        };
        var feature = Feature(("kind", "pole"));

        ProjectLayerScopeStyles.Resolve(feature, Type, [firstLayer, secondLayer], [first, second], Scope(rules: [firstsStyle]))!
            .Should().Match<LayerStyleOptions>(s => s.Color == "#111111" && s.Weight == 4);

        var promoted = ProjectLayerScopeStyles.Resolve(feature, Type, [firstLayer, secondLayer], [first, second], Scope(rules: [promoteSecond, firstsStyle]))!;
        promoted.Color.Should().Be("#222222");
        promoted.Weight.Should().Be(9, "the first rule's override no longer applies: the feature is the promoted rule's");
        first.Priority.Should().Be(1, "the provider's rules are untouched");
        second.Priority.Should().Be(2);
    }

    // ── Hidden / interactive ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Resolve_AnInvisibleType_IsHidden_AndAnUnselectableOne_NotInteractive()
    {
        ProjectLayerScopeStyles.Resolve(Feature(), Type, [], [], Scope(TypeOverride(visible: false)))!.Hidden.Should().BeTrue();
        ProjectLayerScopeStyles.Resolve(Feature(), Type, [], [], Scope(new ProjectLayerOverride { LayerId = Type.Id }))!
            .Hidden.Should().BeFalse("a layer override is visible unless it says otherwise");

        var unselectable = ProjectLayerScopeStyles.Resolve(Feature(), Type, [], [], Scope(TypeOverride(selectable: false)))!;
        unselectable.Hidden.Should().BeFalse();
        unselectable.Interactive.Should().BeFalse();
    }

    [Fact]
    public void Resolve_AnInvisibleOrUnselectableRule_ActsOnItsFeaturesOnly()
    {
        var ruleLayer = new Layer();
        var rule = Rule(ruleLayer, 1, "kind", "pole");
        var hidden = new ProjectRuleOverride { AssetTypeId = Type.Id, RuleId = rule.Id, Visible = false, Selectable = false };
        var scope = Scope(TypeOverride(), [hidden]);

        var pole = ProjectLayerScopeStyles.Resolve(Feature(("kind", "pole")), Type, [ruleLayer], [rule], scope)!;
        pole.Hidden.Should().BeTrue();
        pole.Interactive.Should().BeFalse();

        var tower = ProjectLayerScopeStyles.Resolve(Feature(("kind", "tower")), Type, [ruleLayer], [rule], scope)!;
        tower.Hidden.Should().BeFalse();
        tower.Interactive.Should().BeTrue();
    }

    [Fact]
    public void Resolve_AnInvisibleOrUnselectableClass_ActsOnItsFeaturesOnly()
    {
        var scheme = RangeScheme();
        scheme.Classes[0].Visible = false;
        scheme.Classes[1].Selectable = false;
        var scope = Scope(scheme: scheme);

        ProjectLayerScopeStyles.Resolve(Feature(("v", "5")), Type, [], [], scope)!.Hidden.Should().BeTrue();
        var second = ProjectLayerScopeStyles.Resolve(Feature(("v", "15")), Type, [], [], scope)!;
        second.Hidden.Should().BeFalse();
        second.Interactive.Should().BeFalse();
        var third = ProjectLayerScopeStyles.Resolve(Feature(("v", "25")), Type, [], [], scope)!;
        third.Should().Match<LayerStyleOptions>(s => !s.Hidden && s.Interactive && s.Color == "#333333");
        ProjectLayerScopeStyles.Resolve(Feature(("v", "99")), Type, [], [], scope).Should().BeNull("outside every class, nothing styles it");
    }

    // ── Classes ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Resolve_AClassWithoutAColor_KeepsTheColor_ButTakesItsGraduatedRadius()
    {
        var scheme = RangeScheme(minSize: 4, maxSize: 12);
        scheme.Classes[1].Color = " ";

        var style = ProjectLayerScopeStyles.Resolve(Feature(("v", "15")), TypeWithDefaultLayer(), [TypeLayer], [], Scope(scheme: scheme))!;

        style.Color.Should().Be("#00aa00");
        style.FillColor.Should().Be("#00bb00");
        style.Radius.Should().Be(8);
    }

    [Theory]
    [InlineData("5", 4)]
    [InlineData("15", 8)]
    [InlineData("30", 12)]
    public void Resolve_AGraduatedScheme_SizesTheClassesInLegendOrder(string value, double radius) =>
        ProjectLayerScopeStyles.Resolve(Feature(("v", value)), Type, [], [], Scope(scheme: RangeScheme(4, 12)))!
            .Radius.Should().Be(radius);

    [Fact]
    public void Resolve_ASchemeWithoutBothSizes_KeepsTheRadius() =>
        ProjectLayerScopeStyles.Resolve(Feature(("v", "15")), Type, [], [], Scope(scheme: RangeScheme(minSize: 4)))!
            .Radius.Should().Be(8);

    [Fact]
    public void GraduatedSize_InterpolatesLinearly_OneClassIsTheMinimum_NoRangeIsNull()
    {
        var scheme = RangeScheme(4, 12);

        ProjectLayerScopeStyles.GraduatedSize(scheme, 0).Should().Be(4);
        ProjectLayerScopeStyles.GraduatedSize(scheme, 1).Should().Be(8);
        ProjectLayerScopeStyles.GraduatedSize(scheme, 2).Should().Be(12);
        ProjectLayerScopeStyles.GraduatedSize(new ProjectClassificationScheme { MinSize = 4, MaxSize = 12, Classes = [new()] }, 0).Should().Be(4);
        ProjectLayerScopeStyles.GraduatedSize(new ProjectClassificationScheme { MinSize = 4, MaxSize = 12 }, 0).Should().Be(4);
        ProjectLayerScopeStyles.GraduatedSize(RangeScheme(maxSize: 12), 1).Should().BeNull();
        ProjectLayerScopeStyles.GraduatedSize(RangeScheme(minSize: 4), 1).Should().BeNull();
    }

    /// <summary>The table geoassets.maplibre.test.mjs's classIndexOf parity test answers the same way.</summary>
    [Theory]
    [InlineData("0", 0)]
    [InlineData("9.99", 0)]
    [InlineData("10", 1)]
    [InlineData("19.5", 1)]
    [InlineData("20", 2)]
    [InlineData("30", 2)]
    [InlineData("30.01", -1)]
    [InlineData("-0.1", -1)]
    [InlineData("1e1", 1)]
    [InlineData(" 15 ", 1)]
    [InlineData("abc", -1)]
    [InlineData("", -1)]
    [InlineData("1,5", -1)]
    public void ClassIndexOf_Range_HalfOpen_LastInclusive(string value, int expected) =>
        ProjectLayerScopeStyles.ClassIndexOf(RangeScheme(), Feature(("v", value))).Should().Be(expected);

    /// <summary>The table geoassets.maplibre.test.mjs's classIndexOf parity test answers the same way.</summary>
    [Theory]
    [InlineData("A", 0)]
    [InlineData("a", -1)]
    [InlineData("b", 1)]
    [InlineData("", 2)]
    [InlineData("c", -1)]
    public void ClassIndexOf_UniqueValues_OrdinalText(string value, int expected) =>
        ProjectLayerScopeStyles.ClassIndexOf(UniqueScheme(), Feature(("v", value))).Should().Be(expected);

    [Theory]
    [InlineData("Infinity")]
    [InlineData("NaN")]
    [InlineData("-Infinity")]
    public void ClassIndexOf_NonFiniteNumbers_FallInNoClass(string value) =>
        ProjectLayerScopeStyles.ClassIndexOf(RangeScheme(), Feature(("v", value))).Should().Be(-1);

    [Fact]
    public void ClassIndexOf_NoAttribute_OrAClassWithoutBounds_IsNoClass()
    {
        ProjectLayerScopeStyles.ClassIndexOf(RangeScheme(), Feature()).Should().Be(-1);

        var scheme = RangeScheme();
        scheme.Classes[0].Max = null;
        ProjectLayerScopeStyles.ClassIndexOf(scheme, Feature(("v", "5"))).Should().Be(-1);
        ProjectLayerScopeStyles.ClassIndexOf(scheme, Feature(("v", "15"))).Should().Be(1);
    }

    [Fact]
    public void ClassIndexOf_And_Rotation_ParseInvariantly_WhateverTheCurrentCulture()
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("pt-BR");

            ProjectLayerScopeStyles.ClassIndexOf(RangeScheme(), Feature(("v", "9.5"))).Should().Be(0);
            ProjectLayerScopeStyles.ClassIndexOf(RangeScheme(), Feature(("v", "9,5"))).Should().Be(-1);
            var o = new ProjectStyleOverride { RotationField = "heading", RotationAngle = 10 };
            ProjectLayerScopeStyles.Resolve(Feature(("heading", "12.5")), Type, [], [], Scope(TypeOverride(o)))!.Rotation.Should().Be(12.5);
            ProjectLayerScopeStyles.Resolve(Feature(("heading", "12,5")), Type, [], [], Scope(TypeOverride(o)))!.Rotation.Should().Be(10);
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    // ── Rotation ───────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("heading", "45", 30.0, 45.0)]
    [InlineData("heading", "-90.5", null, -90.5)]
    [InlineData("heading", "north", 30.0, 30.0)]
    [InlineData("missing", "45", 30.0, 30.0)]
    [InlineData("heading", "Infinity", 30.0, 30.0)]
    [InlineData(" ", "45", 30.0, 30.0)]
    [InlineData(null, "45", 30.0, 30.0)]
    [InlineData("heading", "north", null, null)]
    public void Resolve_Rotation_TheFieldsNumber_ElseTheAngle(string? field, string heading, double? angle, double? expected)
    {
        var o = new ProjectStyleOverride { RotationField = field, RotationAngle = angle };

        ProjectLayerScopeStyles.Resolve(Feature(("heading", heading)), Type, [], [], Scope(TypeOverride(o)))!
            .Rotation.Should().Be(expected);
    }

    [Fact]
    public void Resolve_ARulesRotation_OverridesTheTypes_ButNotWithNothing()
    {
        var ruleLayer = new Layer();
        var rule = Rule(ruleLayer, 1, "kind", "pole");
        var typeOverride = TypeOverride(new ProjectStyleOverride { RotationAngle = 30 });
        var withAngle = new ProjectRuleOverride { AssetTypeId = Type.Id, RuleId = rule.Id, StyleOverride = new ProjectStyleOverride { RotationAngle = 90 } };
        var without = new ProjectRuleOverride { AssetTypeId = Type.Id, RuleId = rule.Id, StyleOverride = new ProjectStyleOverride { Weight = 1 } };
        var pole = Feature(("kind", "pole"));

        ProjectLayerScopeStyles.Resolve(pole, Type, [ruleLayer], [rule], Scope(typeOverride, [withAngle]))!.Rotation.Should().Be(90);
        ProjectLayerScopeStyles.Resolve(pole, Type, [ruleLayer], [rule], Scope(typeOverride, [without]))!.Rotation.Should().Be(30);
    }

    // ── ToJsStyle / arguments ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void ToJsStyle_EmptyDashArrayAndIconUrl_AreNull()
    {
        var style = ProjectLayerScopeStyles.ToJsStyle(new Layer { DashArray = "", IconUrl = "" });

        style.DashArray.Should().BeNull();
        style.IconUrl.Should().BeNull();
        style.Hidden.Should().BeFalse();
        style.Interactive.Should().BeTrue();
        style.OffsetX.Should().BeNull();
        style.Rotation.Should().BeNull();
    }

    [Fact]
    public void NullArguments_Throw()
    {
        FluentActions.Invoking(() => ProjectLayerScopeStyles.Resolve(null!, Type, [], [], null)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ProjectLayerScopeStyles.Resolve(Feature(), null!, [], [], null)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ProjectLayerScopeStyles.Resolve(Feature(), Type, null!, [], null)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ProjectLayerScopeStyles.Resolve(Feature(), Type, [], null!, null)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ProjectLayerScopeStyles.ToJsStyle(null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ProjectLayerScopeStyles.ClassIndexOf(null!, Feature())).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ProjectLayerScopeStyles.ClassIndexOf(RangeScheme(), null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ProjectLayerScopeStyles.GraduatedSize(null!, 0)).Should().Throw<ArgumentNullException>();
    }
}
