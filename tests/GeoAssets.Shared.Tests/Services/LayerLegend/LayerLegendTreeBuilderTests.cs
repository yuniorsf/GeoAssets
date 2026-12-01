using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Services.LayerLegend;
using Xunit;
using static GeoAssets.Shared.Tests.Services.LayerLegend.LegendFixtures;

namespace GeoAssets.Shared.Tests.Services.LayerLegend;

/// <summary>
/// XD01-504 — <see cref="LayerLegendTreeBuilder"/>: asset types by effective draw order (no override = 0, ties in provider
/// order), rules by effective priority (then own priority, then provider order), classes from the tenant's scheme, scope
/// entries matched per tenant, and the customized flags ignoring order-only overrides.
/// </summary>
public sealed class LayerLegendTreeBuilderTests
{
    [Fact]
    public void Build_NullSources_Throws()
    {
        var act = () => LayerLegendTreeBuilder.Build(null!, null);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Build_KeepsSourceOrderAndPassesItsFieldsThrough_TenantNormalized()
    {
        var kernel = Source(null, [Type("A")]);
        var silo = Source("  coelba.local ", [], kind: LayerLegendSourceKind.Silo, enabled: false);

        var tree = LayerLegendTreeBuilder.Build([kernel, silo], null);

        tree.Select(s => s.EntryId).Should().Equal(kernel.EntryId, silo.EntryId);
        tree[1].Kind.Should().Be(LayerLegendSourceKind.Silo);
        tree[1].TenantDomain.Should().Be(Coelba);
        tree[1].IsEnabled.Should().BeFalse();
        tree[1].Name.Should().Be(silo.Name);
        tree[1].AssetTypes.Should().BeEmpty();
    }

    [Fact]
    public void Build_NoScope_ProviderOrderEverythingVisibleAndNothingCustomized()
    {
        var a = Type("A");
        var b = Type("B");

        var node = BuildSingle(Source(null, [a, b]));

        node.AssetTypes.Select(t => t.AssetType.Name).Should().Equal("A", "B");
        node.AssetTypes.Should().OnlyContain(t =>
            t.Visible && t.Selectable && !t.HasOverride && !t.HasStyleOverride && !t.IsCustomized && t.SortOrder == 0
            && t.Classification == null && t.Classes.Count == 0);
    }

    [Fact]
    public void Build_AssetTypes_ByEffectiveSortOrderDescending_TiesInProviderOrder()
    {
        var a = Type("A");
        var b = Type("B");
        var c = Type("C");
        var d = Type("D");
        var scope = new ProjectLayerScope
        {
            Overrides =
            [
                new ProjectLayerOverride { LayerId = c.Id, Visible = true, SortOrder = 5 },
                new ProjectLayerOverride { LayerId = a.Id, Visible = true, SortOrder = -1 },
            ],
        };

        var node = BuildSingle(Source(null, [a, b, c, d]), scope);

        node.AssetTypes.Select(t => t.AssetType.Name).Should().Equal("C", "B", "D", "A");
        node.AssetTypes.Select(t => t.SortOrder).Should().Equal(5, 0, 0, -1);
    }

    [Fact]
    public void Build_MatchesScopeEntriesOfTheSourcesTenantOnly_IgnoringCase()
    {
        var a = Type("A");
        var scope = new ProjectLayerScope
        {
            Overrides =
            [
                new ProjectLayerOverride { TenantDomain = null, LayerId = a.Id, Visible = false, Selectable = true, SortOrder = 1 },
                new ProjectLayerOverride { TenantDomain = "COELBA.LOCAL", LayerId = a.Id, Visible = true, Selectable = false, SortOrder = 2 },
            ],
        };

        var tree = LayerLegendTreeBuilder.Build([Source(null, [a]), Source(Coelba, [a], kind: LayerLegendSourceKind.Silo)], scope);

        tree[0].AssetTypes[0].Visible.Should().BeFalse();
        tree[0].AssetTypes[0].Selectable.Should().BeTrue();
        tree[0].AssetTypes[0].SortOrder.Should().Be(1);
        tree[0].AssetTypes[0].TenantDomain.Should().BeNull();
        tree[1].AssetTypes[0].Visible.Should().BeTrue();
        tree[1].AssetTypes[0].Selectable.Should().BeFalse();
        tree[1].AssetTypes[0].SortOrder.Should().Be(2);
        tree[1].AssetTypes[0].TenantDomain.Should().Be(Coelba);
        tree[1].AssetTypes[0].Key.Should().Be(new LayerLegendItemKey(Coelba, a.Id));
    }

    [Fact]
    public void Build_Rules_ByEffectivePriority_ThenOwnPriority_ThenProviderOrder()
    {
        var type = Type("Pole");
        var layer = Layer("Wood");
        var r10 = Rule(type, layer, 10);
        var r5a = Rule(type, layer, 5);
        var r5b = Rule(type, layer, 5);
        var r9 = Rule(type, layer, 9);
        var r3 = Rule(type, layer, 3);
        var other = Rule(Type("Other"), layer, 0);
        var scope = new ProjectLayerScope
        {
            RuleOverrides =
            [
                new ProjectRuleOverride { AssetTypeId = type.Id, RuleId = r9.Id, PriorityOverride = 1 },
                new ProjectRuleOverride { AssetTypeId = type.Id, RuleId = r3.Id, PriorityOverride = 1 },
            ],
        };

        var node = BuildSingle(Source(null, [type], [layer], [r10, r5a, r5b, r9, r3, other]), scope).AssetTypes[0];

        node.Rules.Select(r => r.RuleId).Should().Equal(r3.Id, r9.Id, r5a.Id, r5b.Id, r10.Id);
        node.Rules.Select(r => r.Priority).Should().Equal(1, 1, 5, 5, 10);
        node.Rules.Should().OnlyContain(r => r.AssetTypeId == type.Id && r.LayerName == "Wood");
    }

    [Fact]
    public void Build_PriorityOnlyRuleOverride_IsAnOverrideButNotCustomized()
    {
        var type = Type("Pole");
        var layer = Layer("L");
        var rule = Rule(type, layer, 4);
        var scope = new ProjectLayerScope
        {
            RuleOverrides = [new ProjectRuleOverride { AssetTypeId = type.Id, RuleId = rule.Id, PriorityOverride = 0 }],
        };

        var node = BuildSingle(Source(null, [type], [layer], [rule]), scope).AssetTypes[0];

        node.Rules[0].HasOverride.Should().BeTrue();
        node.Rules[0].IsCustomized.Should().BeFalse();
        node.IsCustomized.Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Build_ALabelOfItsTenant_EnabledOrNot_MakesTheTypeCustomized(bool enabled)
    {
        var type = Type("Pole");
        var scope = new ProjectLayerScope
        {
            Labels = [new ProjectLabelConfig { TenantDomain = "Coelba.Local", AssetTypeId = type.Id, Enabled = enabled, TextField = "name" }],
        };

        var silo = BuildSingle(Source(Coelba, [type], kind: LayerLegendSourceKind.Silo), scope).AssetTypes[0];
        var kernel = BuildSingle(Source(null, [type]), scope).AssetTypes[0];

        silo.HasLabel.Should().BeTrue();
        silo.IsCustomized.Should().BeTrue();
        kernel.HasLabel.Should().BeFalse("another tenant's label is not this source's");
        kernel.IsCustomized.Should().BeFalse();
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void Build_RuleHiddenUnselectableOrRestyled_IsCustomized_AndSoIsItsType(bool visible, bool selectable, bool styled)
    {
        var type = Type("Pole");
        var layer = Layer("L");
        var rule = Rule(type, layer, 4);
        var scope = new ProjectLayerScope
        {
            RuleOverrides =
            [
                new ProjectRuleOverride
                {
                    AssetTypeId = type.Id, RuleId = rule.Id, Visible = visible, Selectable = selectable,
                    StyleOverride = styled ? new ProjectStyleOverride { Color = "#00ff00" } : null,
                },
            ],
        };

        var node = BuildSingle(Source(null, [type], [layer], [rule]), scope).AssetTypes[0];

        node.Rules[0].IsCustomized.Should().BeTrue();
        node.Rules[0].Visible.Should().Be(visible);
        node.Rules[0].Selectable.Should().Be(selectable);
        node.Rules[0].HasStyleOverride.Should().Be(styled);
        node.IsCustomized.Should().BeTrue();
        node.HasOverride.Should().BeFalse("only the rule has an override");
    }

    [Fact]
    public void Build_RuleOfAMissingLayer_HasAnEmptyLayerName_AndTheTypesSwatch()
    {
        var type = Type("Pole", GeometryType.Point, "#445566");
        var rule = new LayerRule { Id = Guid.NewGuid(), AssetTypeId = type.Id, LayerId = Guid.NewGuid(), Priority = 0 };

        var node = BuildSingle(Source(null, [type], [], [rule])).AssetTypes[0];

        node.Rules[0].LayerName.Should().BeEmpty();
        node.Rules[0].Swatch.Should().Be(node.Swatch);
    }

    [Fact]
    public void Build_OrderOnlyOverride_HasOverrideButIsNotCustomized()
    {
        var a = Type("A");
        var scope = new ProjectLayerScope
        {
            Overrides = [new ProjectLayerOverride { LayerId = a.Id, Visible = true, Selectable = true, SortOrder = 3 }],
        };

        var node = BuildSingle(Source(null, [a]), scope).AssetTypes[0];

        node.HasOverride.Should().BeTrue();
        node.HasStyleOverride.Should().BeFalse();
        node.IsCustomized.Should().BeFalse();
    }

    [Fact]
    public void Build_EmptyStyleOverride_IsNotAStyleChange()
    {
        var a = Type("A");
        var scope = new ProjectLayerScope
        {
            Overrides = [new ProjectLayerOverride { LayerId = a.Id, Visible = true, Selectable = true, Style = new ProjectStyleOverride() }],
        };

        BuildSingle(Source(null, [a]), scope).AssetTypes[0].IsCustomized.Should().BeFalse();
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void Build_TypeHiddenUnselectableOrRestyled_IsCustomized(bool visible, bool selectable, bool styled)
    {
        var a = Type("A");
        var scope = new ProjectLayerScope
        {
            Overrides =
            [
                new ProjectLayerOverride
                {
                    LayerId = a.Id, Visible = visible, Selectable = selectable,
                    Style = styled ? new ProjectStyleOverride { Radius = 12 } : null,
                },
            ],
        };

        var node = BuildSingle(Source(null, [a]), scope).AssetTypes[0];

        node.IsCustomized.Should().BeTrue();
        node.HasStyleOverride.Should().Be(styled);
    }

    [Fact]
    public void Build_Classes_FromTheTenantsScheme_WithColorsCountsAndKeys()
    {
        var a = Type("Pole", GeometryType.Point, "#999999");
        var kernelScheme = Scheme(null, a.Id, ("Concrete", "#cccccc"));
        var siloScheme = Scheme(Coelba, a.Id, ("Steel", "#1e66f5"), ("Wood", "#df8e1d"));
        siloScheme.Classes[0].Count = 12;
        siloScheme.Classes[1].Visible = false;
        var scope = new ProjectLayerScope { Classifications = [kernelScheme, siloScheme] };

        var node = BuildSingle(Source(Coelba, [a], kind: LayerLegendSourceKind.Silo), scope).AssetTypes[0];

        node.Classification.Should().BeSameAs(siloScheme);
        node.IsCustomized.Should().BeTrue("a classification is a customization");
        node.Classes.Select(c => c.Label).Should().Equal("Steel", "Wood");
        node.Classes.Select(c => c.Index).Should().Equal(0, 1);
        node.Classes[0].Count.Should().Be(12);
        node.Classes[1].Count.Should().BeNull();
        node.Classes[0].Swatch.Color.Should().Be("#1e66f5");
        node.Classes[1].Swatch.FillColor.Should().Be("#df8e1d");
        node.Classes[0].IsCustomized.Should().BeFalse();
        node.Classes[1].IsCustomized.Should().BeTrue();
        node.Classes[1].Key.Should().Be(new LayerLegendItemKey(Coelba, a.Id, ClassIndex: 1));
    }

    [Fact]
    public void Build_RuleSwatch_LayersTheRuleLayer_ThenTheTypeOverride_ThenTheRuleOverride()
    {
        var typeLayer = Layer("Type layer", GeometryType.LineString, "#000001");
        var ruleLayer = Layer("Rule layer", GeometryType.LineString, "#000002");
        var type = Type("Cable", GeometryType.LineString, defaultLayerId: typeLayer.Id);
        var rule = Rule(type, ruleLayer, 0);
        var scope = new ProjectLayerScope
        {
            Overrides =
            [
                new ProjectLayerOverride
                {
                    LayerId = type.Id, Visible = true, Selectable = true,
                    Style = new ProjectStyleOverride { Color = "#00000a", Weight = 4 },
                },
            ],
            RuleOverrides =
            [
                new ProjectRuleOverride { AssetTypeId = type.Id, RuleId = rule.Id, StyleOverride = new ProjectStyleOverride { Color = "#00000b" } },
            ],
        };

        var node = BuildSingle(Source(null, [type], [typeLayer, ruleLayer], [rule]), scope).AssetTypes[0];

        node.Swatch.Color.Should().Be("#00000a");
        node.Swatch.Weight.Should().Be(4);
        node.Rules[0].Swatch.Color.Should().Be("#00000b");
        node.Rules[0].Swatch.Weight.Should().Be(4);
        node.Rules[0].Swatch.FillColor.Should().Be(ruleLayer.FillColor);
        node.Rules[0].Key.Should().Be(new LayerLegendItemKey(null, type.Id, rule.Id));
    }

    [Fact]
    public void Build_RuleSwatchWithoutGeometry_TakesTheTypes()
    {
        var type = Type("Any", geometry: null);
        var rule = new LayerRule { Id = Guid.NewGuid(), AssetTypeId = type.Id, LayerId = Guid.NewGuid() };

        var node = BuildSingle(Source(null, [type], [], [rule])).AssetTypes[0];

        node.Rules[0].Swatch.Geometry.Should().BeNull();
        LayerLegendSwatchSvg.Shape(node.Rules[0].Swatch).Should().Be(GeometryType.Polygon);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    [Fact]
    public void Helpers_NullScope_FindNothingAndSortOrderZero()
    {
        LayerLegendTreeBuilder.FindLayerOverride(null, null, Guid.NewGuid()).Should().BeNull();
        LayerLegendTreeBuilder.FindRuleOverride(null, null, Guid.NewGuid(), Guid.NewGuid()).Should().BeNull();
        LayerLegendTreeBuilder.FindClassification(null, null, Guid.NewGuid()).Should().BeNull();
        LayerLegendTreeBuilder.SortOrderOf(null, null, Guid.NewGuid()).Should().Be(0);
    }

    [Fact]
    public void Helpers_FindPerTenantAndId()
    {
        var typeId = Guid.NewGuid();
        var ruleId = Guid.NewGuid();
        var scope = new ProjectLayerScope
        {
            Overrides = [new ProjectLayerOverride { TenantDomain = Coelba, LayerId = typeId, SortOrder = 6 }],
            RuleOverrides = [new ProjectRuleOverride { TenantDomain = Coelba, AssetTypeId = typeId, RuleId = ruleId }],
            Classifications = [Scheme(Coelba, typeId)],
        };

        LayerLegendTreeBuilder.SortOrderOf(scope, "Coelba.Local", typeId).Should().Be(6);
        LayerLegendTreeBuilder.SortOrderOf(scope, null, typeId).Should().Be(0);
        LayerLegendTreeBuilder.FindRuleOverride(scope, Coelba, typeId, ruleId).Should().BeSameAs(scope.RuleOverrides[0]);
        LayerLegendTreeBuilder.FindRuleOverride(scope, Coelba, Guid.NewGuid(), ruleId).Should().BeNull("the asset type must match too");
        LayerLegendTreeBuilder.FindRuleOverride(scope, " ", typeId, ruleId).Should().BeNull();
        LayerLegendTreeBuilder.FindClassification(scope, Coelba, typeId).Should().BeSameAs(scope.Classifications[0]);
        LayerLegendTreeBuilder.FindClassification(scope, null, typeId).Should().BeNull();
    }

    [Fact]
    public void ConditionSummary_JoinsConditionsWithAnd_UsingOperatorSymbols()
    {
        var rule = new LayerRule
        {
            Conditions =
            [
                new LayerRuleCondition { Attribute = "material", Operator = LayerRuleOperator.Equals, Value = "wood" },
                new LayerRuleCondition { Attribute = "status", Operator = LayerRuleOperator.NotEquals, Value = "retired" },
                new LayerRuleCondition { Attribute = "height", Operator = LayerRuleOperator.GreaterThanOrEqual, Value = "9" },
                new LayerRuleCondition { Attribute = "age", Operator = LayerRuleOperator.LessThanOrEqual, Value = "30" },
            ],
        };

        LayerLegendTreeBuilder.ConditionSummary(rule).Should().Be("material = wood AND status ≠ retired AND height ≥ 9 AND age ≤ 30");
    }

    [Fact]
    public void ConditionSummary_NoConditions_IsEmpty()
    {
        LayerLegendTreeBuilder.ConditionSummary(new LayerRule()).Should().BeEmpty();
    }

    [Fact]
    public void ConditionSummary_NullRule_Throws()
    {
        var act = () => LayerLegendTreeBuilder.ConditionSummary(null!);

        act.Should().Throw<ArgumentNullException>();
    }
}
