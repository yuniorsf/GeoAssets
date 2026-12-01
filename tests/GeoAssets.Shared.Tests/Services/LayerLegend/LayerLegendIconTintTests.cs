using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Services.LayerLegend;
using Xunit;
using static GeoAssets.Shared.Tests.Services.LayerLegend.LegendFixtures;

namespace GeoAssets.Shared.Tests.Services.LayerLegend;

/// <summary>
/// XD01-510 — the legend's tinted icons: a swatch carries <see cref="LayerLegendSwatch.IconTint"/> as the map resolves it —
/// its layer's, else its asset type's, then the Project's type and rule overrides (an explicit <c>false</c> replacing an
/// inherited <c>true</c>) — and <see cref="LayerLegendSwatch.Tinted"/> is whether it is <c>true</c>; a tint alone is a change
/// (<see cref="LayerLegendSwatches.Changes"/>); a class recolours a tinted swatch and keeps it tinted.
/// </summary>
public sealed class LayerLegendIconTintTests
{
    private static LayerLegendSwatch PointSwatch(bool? tint) =>
        new(GeometryType.Point, "#111111", "#222222", 0.5, 2, 6, null, "/icons/pole.svg", MarkerShape: MarkerShape.Icon, IconTint: tint);

    private static Layer TintLayer(string name, bool? tint, string color = "#aa0000")
    {
        var layer = Layer(name, color: color);
        layer.IconTint = tint;
        return layer;
    }

    private static AssetType IconType(bool? tint = null)
    {
        var type = Type("Poste");
        type.IconUrl = "/icons/pole.svg";
        type.IconTint = tint;
        return type;
    }

    // ── Swatch ───────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void Tinted_IsOnlyAnExplicitTrue(bool? tint, bool expected) => PointSwatch(tint).Tinted.Should().Be(expected);

    [Fact]
    public void ANewSwatch_SetsNoTint() =>
        new LayerLegendSwatch(GeometryType.Point, "#000", "#000", 1, 1, 1, null, null).IconTint.Should().BeNull();

    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public void FromLayer_AndDefault_CarryTheirTint(bool? tint)
    {
        LayerLegendSwatches.FromLayer(TintLayer("L", tint)).IconTint.Should().Be(tint);
        LayerLegendSwatches.Default(IconType(tint)).IconTint.Should().Be(tint);
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(null, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, true)]
    public void ForAssetType_TheDefaultLayersTint_ElseTheTypes(bool? layerTint, bool? typeTint, bool? expected)
    {
        var layer = TintLayer("Default", layerTint);
        var type = IconType(typeTint);
        type.DefaultLayerId = layer.Id;

        LayerLegendSwatches.ForAssetType(type, [layer]).IconTint.Should().Be(expected);
    }

    [Fact]
    public void ForRule_WithTheType_ALayerWithoutATint_TakesTheTypes_AndItsOwnWins()
    {
        var type = IconType(true);
        var unset = TintLayer("Unset", null);
        var plain = TintLayer("Plain", false);
        var typeSwatch = LayerLegendSwatches.ForAssetType(type, [unset, plain]);

        LayerLegendSwatches.ForRule(Rule(type, unset, 1), [unset, plain], typeSwatch, type).IconTint.Should().BeTrue();
        LayerLegendSwatches.ForRule(Rule(type, plain, 1), [unset, plain], typeSwatch, type).IconTint.Should().BeFalse();
        LayerLegendSwatches.ForRule(Rule(type, unset, 1), [unset, plain], typeSwatch).IconTint.Should().BeNull("without the type: the layer's own");
    }

    [Fact]
    public void ForRule_AMissingLayer_IsTheTypesSwatch_TintIncluded()
    {
        var type = IconType(true);
        var typeSwatch = LayerLegendSwatches.Default(type);

        LayerLegendSwatches.ForRule(Rule(type, TintLayer("Gone", false), 1), [], typeSwatch, type).Should().BeSameAs(typeSwatch);
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(null, true, true)]
    [InlineData(true, null, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    public void Overlay_AnOverridesTint_Wins_AndNoneInherits(bool? swatchTint, bool? overrideTint, bool? expected) =>
        LayerLegendSwatches.Overlay(PointSwatch(swatchTint), new ProjectStyleOverride { IconTint = overrideTint }).IconTint.Should().Be(expected);

    [Fact]
    public void Changes_ATintAlone_IsAChange_EvenFalse()
    {
        LayerLegendSwatches.Changes(new ProjectStyleOverride { IconTint = true }).Should().BeTrue();
        LayerLegendSwatches.Changes(new ProjectStyleOverride { IconTint = false }).Should().BeTrue("false replaces an inherited true");
        LayerLegendSwatches.Changes(new ProjectStyleOverride()).Should().BeFalse();
    }

    [Fact]
    public void ForClass_Recolours_AndKeepsTheTint()
    {
        var scheme = Scheme(null, Guid.NewGuid(), ("wood", "#8b4513"), ("steel", "#708090"));

        var cls = LayerLegendSwatches.ForClass(PointSwatch(true), scheme, 1);

        cls.Tinted.Should().BeTrue();
        (cls.Color, cls.FillColor).Should().Be(("#708090", "#708090"));
    }

    // ── The tree ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheTree_ATintedPoste_EachRuleInItsOwnColor_ARuleOverrideUntinting()
    {
        var poste = IconType();
        var ok = TintLayer("Ok", null, "#00ff00");
        var over = TintLayer("Over", null, "#ff0000");
        poste.DefaultLayerId = ok.Id;
        var okRule = Rule(poste, ok, 2, new LayerRuleCondition { Attribute = "occupancyClass", Value = "Ok" });
        var overRule = Rule(poste, over, 1, new LayerRuleCondition { Attribute = "occupancyClass", Value = "OverCapacity" });
        var scope = new ProjectLayerScope
        {
            Overrides = [new ProjectLayerOverride { LayerId = poste.Id, Visible = true, Style = new ProjectStyleOverride { IconTint = true } }],
            RuleOverrides = [new ProjectRuleOverride { AssetTypeId = poste.Id, RuleId = overRule.Id, StyleOverride = new ProjectStyleOverride { IconTint = false } }],
        };

        var node = BuildSingle(Source(null, [poste], [ok, over], [okRule, overRule]), scope).AssetTypes.Single();

        node.Swatch.Tinted.Should().BeTrue();
        node.Swatch.Marker.Should().Be(MarkerShape.Icon);
        node.HasStyleOverride.Should().BeTrue("a tint-only override changes the style");
        var rules = node.Rules.ToDictionary(r => r.RuleId);
        (rules[okRule.Id].Swatch.Tinted, rules[okRule.Id].Swatch.Color).Should().Be((true, "#00ff00"));
        (rules[overRule.Id].Swatch.Tinted, rules[overRule.Id].Swatch.Color).Should().Be((false, "#ff0000"));
    }

    [Fact]
    public void TheTree_ATypesOwnTint_ReachesItsRulesAndClasses()
    {
        var poste = IconType(true);
        var layer = TintLayer("L", null);
        var rule = Rule(poste, layer, 1);
        var scope = new ProjectLayerScope { Classifications = [Scheme(null, poste.Id, ("wood", "#8b4513"))] };

        var node = BuildSingle(Source(null, [poste], [layer], [rule]), scope).AssetTypes.Single();

        node.Swatch.Tinted.Should().BeTrue();
        node.Rules.Single().Swatch.Tinted.Should().BeTrue();
        node.Classes.Single().Swatch.Should().Match<LayerLegendSwatch>(s => s.Tinted && s.Color == "#8b4513");
    }
}
