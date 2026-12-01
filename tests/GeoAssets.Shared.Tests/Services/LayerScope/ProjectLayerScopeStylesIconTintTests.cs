using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.LayerScope;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerScope;

/// <summary>
/// XD01-510 — the icon tint under <see cref="ProjectLayerScopeStyles"/> (the overlay's and Leaflet's style): it resolves like
/// the marker, member by member — catalog layer → asset type → Project type override → Project rule override, an explicit
/// <c>false</c> at any step replacing an inherited <c>true</c> — into <see cref="LayerStyleOptions.IconTint"/> (<c>false</c>
/// = untinted, the default); a class's color and size keep it; an untinted catalog resolves exactly as before.
/// </summary>
public sealed class ProjectLayerScopeStylesIconTintTests
{
    private static readonly Guid TypeId = Guid.NewGuid();

    private static AssetType Type(bool? tint = null, string icon = "/icons/pole.svg", Guid? defaultLayer = null, MarkerShape? shape = null) =>
        new() { Id = TypeId, Color = "#aa0000", IconUrl = icon, IconTint = tint, DefaultLayerId = defaultLayer, MarkerShape = shape };

    private static Layer Layer(bool? tint = null, string color = "#00aa00", string icon = "") =>
        new() { Id = Guid.NewGuid(), Color = color, FillColor = color, Radius = 6, Weight = 2, FillOpacity = 0.5, IconUrl = icon, IconTint = tint };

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

    private static TenantLayerScope Scope(
        ProjectStyleOverride? typeStyle = null, LayerRule? rule = null, ProjectStyleOverride? ruleStyle = null,
        ProjectClassificationScheme? scheme = null) =>
        TenantLayerScope.For(new ProjectLayerScope
        {
            Overrides = typeStyle is null ? [] : [new ProjectLayerOverride { LayerId = TypeId, Visible = true, Style = typeStyle }],
            RuleOverrides = rule is null ? [] : [new ProjectRuleOverride { AssetTypeId = TypeId, RuleId = rule.Id, StyleOverride = ruleStyle }],
            Classifications = scheme is null ? [] : [scheme],
        }, tenantDomain: null)!;

    // ── ToJsStyle ────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void ToJsStyle_OfALayer_IsItsTint_UnsetUntinted(bool? tint, bool expected) =>
        ProjectLayerScopeStyles.ToJsStyle(Layer(tint)).IconTint.Should().Be(expected);

    [Theory]
    [InlineData(null, null, false)]
    [InlineData(null, true, true)]
    [InlineData(true, null, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, true)]
    public void ToJsStyle_WithTheType_TheLayersTint_ElseTheTypes(bool? layerTint, bool? typeTint, bool expected) =>
        ProjectLayerScopeStyles.ToJsStyle(Layer(layerTint), Type(typeTint)).IconTint.Should().Be(expected);

    [Fact]
    public void ANewStyle_IsUntinted_ByDefault() =>
        new LayerStyleOptions("#000", 1, 1, "#000", 1, null, null).IconTint.Should().BeFalse();

    // ── Without a scope ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void NoScope_NoLayer_ATintedIconType_IsItsDefaultStyle_Tinted()
    {
        var style = ProjectLayerScopeStyles.Resolve(Feature(), Type(tint: true), [], [], scope: null);

        style.Should().Be(new LayerStyleOptions("#aa0000", 3, 8, "#aa0000", 0.35, DashArray: null, IconUrl: "/icons/pole.svg", IconTint: true));
    }

    [Fact]
    public void NoScope_ATintWithoutAnIcon_IsNoOwnMarker_SoNothingIsStyled()
    {
        ProjectLayerScopeStyles.HasOwnMarker(Type(tint: true, icon: "")).Should().BeFalse();
        ProjectLayerScopeStyles.Resolve(Feature(), Type(tint: true, icon: ""), [], [], scope: null).Should().BeNull("a tint alone draws nothing");
    }

    [Fact]
    public void NoScope_AnUntintedCatalog_ResolvesExactlyAsBefore()
    {
        var layer = Layer(icon: "/icons/layer.png");

        var style = ProjectLayerScopeStyles.Resolve(Feature(), Type(defaultLayer: layer.Id), [layer], [], scope: null);

        style.Should().Be(new LayerStyleOptions("#00aa00", 2, 6, "#00aa00", 0.5, DashArray: null, IconUrl: "/icons/layer.png"));
    }

    [Fact]
    public void NoScope_TheDefaultLayer_WithoutATint_TakesTheTypes()
    {
        var layer = Layer();

        ProjectLayerScopeStyles.Resolve(Feature(), Type(tint: true, defaultLayer: layer.Id), [layer], [], scope: null)!.IconTint.Should().BeTrue();
    }

    [Fact]
    public void NoScope_AMatchedRulesLayer_SaysFalse_OverTheTypesTrue()
    {
        var plain = Layer(tint: false, color: "#ffff00");
        var rule = Rule(plain, 1, "OverCapacity");

        var matched = ProjectLayerScopeStyles.Resolve(Feature("OverCapacity"), Type(tint: true), [plain], [rule], scope: null)!;
        var unmatched = ProjectLayerScopeStyles.Resolve(Feature("Ok"), Type(tint: true), [plain], [rule], scope: null)!;

        matched.IconTint.Should().BeFalse("the rule's layer says untinted");
        matched.Color.Should().Be("#ffff00");
        unmatched.IconTint.Should().BeTrue("no rule: the type's");
    }

    [Fact]
    public void NoScope_TheFeaturesOwnLayer_WinsOverTheMatchedRulesTint()
    {
        var own = Layer(tint: true);
        var ruled = Layer(tint: false);
        var rule = Rule(ruled, 1, "OverCapacity");

        ProjectLayerScopeStyles.Resolve(Feature("OverCapacity", own.Id), Type(), [own, ruled], [rule], scope: null)!.IconTint.Should().BeTrue();
    }

    // ── Under a scope ────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null, true, true)]
    [InlineData(null, false, false)]
    [InlineData(true, null, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    [InlineData(false, null, false)]
    public void Scope_TheTypeOverride_LaysItsTintOverTheCatalogs(bool? catalogTint, bool? overrideTint, bool expected)
    {
        var layer = Layer();

        var style = ProjectLayerScopeStyles.Resolve(
            Feature(), Type(tint: catalogTint, defaultLayer: layer.Id), [layer], [],
            Scope(new ProjectStyleOverride { IconTint = overrideTint, Color = "#123456" }))!;

        style.IconTint.Should().Be(expected);
        style.Color.Should().Be("#123456");
    }

    [Fact]
    public void Scope_ATintOnlyTypeOverride_StylesTheType()
    {
        var style = ProjectLayerScopeStyles.Resolve(Feature(), Type(), [], [], Scope(new ProjectStyleOverride { IconTint = true }))!;

        style.IconTint.Should().BeTrue();
        style.IconUrl.Should().Be("/icons/pole.svg");
        style.Color.Should().Be("#aa0000", "the type's color — what the silhouette is drawn in");
    }

    [Fact]
    public void Scope_TheRuleOverride_LaysOverTheTypeOverride_OnlyForItsFeatures()
    {
        var okLayer = Layer(color: "#00ff00");
        var overLayer = Layer(color: "#ff0000");
        var okRule = Rule(okLayer, 2, "Ok");
        var overRule = Rule(overLayer, 1, "OverCapacity");
        var scope = Scope(new ProjectStyleOverride { IconTint = true }, overRule, new ProjectStyleOverride { IconTint = false });
        var type = Type();

        var over = ProjectLayerScopeStyles.Resolve(Feature("OverCapacity"), type, [okLayer, overLayer], [okRule, overRule], scope)!;
        var ok = ProjectLayerScopeStyles.Resolve(Feature("Ok"), type, [okLayer, overLayer], [okRule, overRule], scope)!;

        over.IconTint.Should().BeFalse("its rule override says untinted");
        ok.IconTint.Should().BeTrue("the type override's");
        (over.Color, ok.Color).Should().Be(("#ff0000", "#00ff00"), "each rule's color — what a tinted icon takes");
    }

    [Fact]
    public void Scope_ARuleOverrideWithoutATint_KeepsTheResolvedOne()
    {
        var layer = Layer(tint: true);
        var rule = Rule(layer, 1, "OverCapacity");

        var style = ProjectLayerScopeStyles.Resolve(
            Feature("OverCapacity"), Type(), [layer], [rule], Scope(rule: rule, ruleStyle: new ProjectStyleOverride { Color = "#010203" }))!;

        style.IconTint.Should().BeTrue();
        style.Color.Should().Be("#010203");
    }

    [Fact]
    public void Scope_AClass_RecoloursATintedIcon_AndKeepsItTinted()
    {
        var scheme = new ProjectClassificationScheme
        {
            AssetTypeId = TypeId,
            FieldName = "occupancyClass",
            Method = ProjectClassificationMethod.UniqueValues,
            Classes =
            [
                new ProjectClassificationClass { Value = "Ok", Color = "#111111" },
                new ProjectClassificationClass { Value = "OverCapacity", Color = "#222222" },
            ],
        };

        var style = ProjectLayerScopeStyles.Resolve(Feature("OverCapacity"), Type(tint: true), [], [], Scope(scheme: scheme))!;

        style.IconTint.Should().BeTrue();
        (style.Color, style.FillColor).Should().Be(("#222222", "#222222"));
    }

    [Fact]
    public void Scope_HiddenOrUnselectable_KeepTheTint()
    {
        var scope = TenantLayerScope.For(new ProjectLayerScope
        {
            Overrides = [new ProjectLayerOverride { LayerId = TypeId, Visible = true, Selectable = false, Style = new ProjectStyleOverride { IconTint = true } }],
        }, tenantDomain: null)!;

        var style = ProjectLayerScopeStyles.Resolve(Feature(), Type(), [], [], scope)!;

        style.IconTint.Should().BeTrue();
        style.Interactive.Should().BeFalse("selectability is the built-ins' rule, the tint changes nothing");
    }
}
