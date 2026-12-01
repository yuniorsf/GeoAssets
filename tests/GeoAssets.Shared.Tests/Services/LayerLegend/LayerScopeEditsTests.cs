using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerLegend;
using Xunit;
using static GeoAssets.Shared.Tests.Services.LayerLegend.LegendFixtures;

namespace GeoAssets.Shared.Tests.Services.LayerLegend;

/// <summary>
/// XD01-504 — <see cref="LayerScopeEdits"/>: every edit returns a new scope (a deep copy, <c>null</c> = empty) and never
/// touches the one given; an override created for one change keeps the inherited defaults; a silo's edit never touches the
/// kernel's entries; reorders write every sibling's order; solo toggles; resets keep the legend's order.
/// </summary>
public sealed class LayerScopeEditsTests
{
    private static readonly Guid TypeA = Guid.NewGuid();
    private static readonly Guid RuleA = Guid.NewGuid();

    private static string Snapshot(ProjectLayerScope scope) => JsonSerializer.Serialize(scope);

    private static ProjectLayerScope KernelAndCoelbaScope() => new()
    {
        Overrides =
        [
            new ProjectLayerOverride { TenantDomain = null, LayerId = TypeA, Visible = true, Selectable = true, SortOrder = 4 },
            new ProjectLayerOverride
            {
                TenantDomain = Coelba, LayerId = TypeA, Visible = true, Selectable = true, SortOrder = 0,
                Style = new ProjectStyleOverride { Color = "#123456" },
            },
        ],
        RuleOverrides =
        [
            new ProjectRuleOverride { TenantDomain = null, AssetTypeId = TypeA, RuleId = RuleA, Visible = false },
            new ProjectRuleOverride { TenantDomain = Coelba, AssetTypeId = TypeA, RuleId = RuleA, Visible = false, PriorityOverride = 2 },
        ],
        Classifications = [Scheme(null, TypeA, ("Wood", "#df8e1d")), Scheme(Coelba, TypeA, ("Steel", "#1e66f5"), ("Wood", "#df8e1d"))],
    };

    // ── Clone ────────────────────────────────────────────────────────────────

    [Fact]
    public void Clone_Null_IsAnEmptyScope()
    {
        var clone = LayerScopeEdits.Clone(null);

        clone.Overrides.Should().BeEmpty();
        clone.RuleOverrides.Should().BeEmpty();
        clone.Classifications.Should().BeEmpty();
        clone.Labels.Should().BeEmpty();
    }

    [Fact]
    public void Clone_IsADeepCopy()
    {
        var scope = KernelAndCoelbaScope();

        var clone = LayerScopeEdits.Clone(scope);
        clone.Overrides[1].Style!.Color = "#ffffff";
        clone.Classifications[1].Classes[0].Visible = false;

        clone.Should().NotBeSameAs(scope);
        clone.Overrides.Should().NotBeSameAs(scope.Overrides);
        scope.Overrides[1].Style!.Color.Should().Be("#123456");
        scope.Classifications[1].Classes[0].Visible.Should().BeTrue();
    }

    // ── Asset type visibility / selectability ────────────────────────────────

    [Fact]
    public void SetAssetTypeVisible_NullScope_CreatesAnOverrideWithInheritedDefaults()
    {
        var result = LayerScopeEdits.SetAssetTypeVisible(null, "  coelba.local ", TypeA, visible: false);

        var created = result.Overrides.Should().ContainSingle().Subject;
        created.TenantDomain.Should().Be(Coelba);
        created.LayerId.Should().Be(TypeA);
        created.Visible.Should().BeFalse();
        created.Selectable.Should().BeTrue();
        created.SortOrder.Should().Be(0);
        created.Style.Should().BeNull();
    }

    [Fact]
    public void SetAssetTypeSelectable_CreatedOverrideIsVisible()
    {
        var result = LayerScopeEdits.SetAssetTypeSelectable(null, "", TypeA, selectable: false);

        var created = result.Overrides.Should().ContainSingle().Subject;
        created.TenantDomain.Should().BeNull("a blank tenant is the kernel's");
        created.Visible.Should().BeTrue();
        created.Selectable.Should().BeFalse();
    }

    [Fact]
    public void SetAssetTypeVisible_ExistingOverride_UpdatedInPlaceIgnoringTenantCase_InputUntouched()
    {
        var scope = KernelAndCoelbaScope();
        var before = Snapshot(scope);

        var result = LayerScopeEdits.SetAssetTypeVisible(scope, "COELBA.LOCAL", TypeA, visible: false);

        result.Should().NotBeSameAs(scope);
        Snapshot(scope).Should().Be(before);
        result.Overrides.Should().HaveCount(2);
        var coelba = result.Overrides.Single(o => string.Equals(o.TenantDomain, Coelba, StringComparison.Ordinal));
        coelba.Visible.Should().BeFalse();
        coelba.Style!.Color.Should().Be("#123456", "the other members stay");
    }

    [Fact]
    public void SetAssetTypeVisible_OnASilo_NeverTouchesTheKernelsEntry()
    {
        var scope = KernelAndCoelbaScope();

        var result = LayerScopeEdits.SetAssetTypeVisible(scope, Coelba, TypeA, visible: false);

        result.Overrides.Single(o => o.TenantDomain is null).Should().BeEquivalentTo(scope.Overrides[0]);
    }

    [Fact]
    public void SetAssetTypeVisible_OnTheKernel_NeverTouchesTheSilosEntry()
    {
        var scope = KernelAndCoelbaScope();

        var result = LayerScopeEdits.SetAssetTypeSelectable(scope, null, TypeA, selectable: false);

        result.Overrides.Single(o => o.TenantDomain is null).Selectable.Should().BeFalse();
        result.Overrides.Single(o => string.Equals(o.TenantDomain, Coelba, StringComparison.Ordinal)).Should().BeEquivalentTo(scope.Overrides[1]);
    }

    // ── Rules ────────────────────────────────────────────────────────────────

    [Fact]
    public void SetRuleVisible_NullScope_CreatesARuleOverrideWithInheritedDefaults()
    {
        var rule = Guid.NewGuid();

        var result = LayerScopeEdits.SetRuleVisible(null, " cemig.local", TypeA, rule, visible: false);

        var created = result.RuleOverrides.Should().ContainSingle().Subject;
        created.TenantDomain.Should().Be("cemig.local");
        created.AssetTypeId.Should().Be(TypeA);
        created.RuleId.Should().Be(rule);
        created.Visible.Should().BeFalse();
        created.Selectable.Should().BeTrue();
        created.PriorityOverride.Should().BeNull();
        created.StyleOverride.Should().BeNull();
        result.Overrides.Should().BeEmpty("a rule edit creates no asset type override");
    }

    [Fact]
    public void SetRuleSelectable_ExistingSiloOverride_UpdatedAndKernelUntouched()
    {
        var scope = KernelAndCoelbaScope();
        var before = Snapshot(scope);

        var result = LayerScopeEdits.SetRuleSelectable(scope, Coelba, TypeA, RuleA, selectable: false);

        Snapshot(scope).Should().Be(before);
        result.RuleOverrides.Should().HaveCount(2);
        var coelba = result.RuleOverrides.Single(r => string.Equals(r.TenantDomain, Coelba, StringComparison.Ordinal));
        coelba.Selectable.Should().BeFalse();
        coelba.PriorityOverride.Should().Be(2);
        result.RuleOverrides.Single(r => r.TenantDomain is null).Selectable.Should().BeTrue();
    }

    // ── Classes ──────────────────────────────────────────────────────────────

    [Fact]
    public void SetClassVisibleAndSelectable_ChangeOnlyThatTenantsClass()
    {
        var scope = KernelAndCoelbaScope();
        var before = Snapshot(scope);

        var hidden = LayerScopeEdits.SetClassVisible(scope, Coelba, TypeA, 1, visible: false);
        var unselectable = LayerScopeEdits.SetClassSelectable(hidden, Coelba, TypeA, 0, selectable: false);

        Snapshot(scope).Should().Be(before);
        var coelba = unselectable.Classifications.Single(c => string.Equals(c.TenantDomain, Coelba, StringComparison.Ordinal));
        coelba.Classes[1].Visible.Should().BeFalse();
        coelba.Classes[0].Selectable.Should().BeFalse();
        coelba.Classes[0].Visible.Should().BeTrue();
        unselectable.Classifications.Single(c => c.TenantDomain is null).Classes[0].Should()
            .BeEquivalentTo(scope.Classifications[0].Classes[0]);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    [InlineData(99)]
    public void SetClassVisible_NoSuchClass_ReturnsAnUnchangedCopy(int index)
    {
        var scope = KernelAndCoelbaScope();

        var result = LayerScopeEdits.SetClassVisible(scope, Coelba, TypeA, index, visible: false);

        result.Should().NotBeSameAs(scope);
        Snapshot(result).Should().Be(Snapshot(scope));
    }

    [Fact]
    public void SetClassSelectable_NoClassification_ReturnsAnUnchangedCopy()
    {
        var result = LayerScopeEdits.SetClassSelectable(null, Coelba, Guid.NewGuid(), 0, selectable: false);

        result.Classifications.Should().BeEmpty();
        result.Overrides.Should().BeEmpty();
    }

    // ── MoveAssetType ────────────────────────────────────────────────────────

    private static (LayerLegendSourceNode Node, AssetType A, AssetType B, AssetType C) ThreeTypeSource(string? tenant)
    {
        var a = Type("A");
        var b = Type("B");
        var c = Type("C");
        return (BuildSingle(Source(tenant, [a, b, c])), a, b, c);
    }

    [Fact]
    public void MoveAssetType_WritesEverySiblingsOrderFromItsNewPosition()
    {
        var (source, a, b, c) = ThreeTypeSource(Coelba);

        var result = LayerScopeEdits.MoveAssetType(null, source, c.Id, 0);

        result.Overrides.Should().HaveCount(3);
        result.Overrides.Should().OnlyContain(o => string.Equals(o.TenantDomain, Coelba, StringComparison.Ordinal) && o.Visible && o.Selectable);
        result.Overrides.Single(o => o.LayerId == c.Id).SortOrder.Should().Be(3);
        result.Overrides.Single(o => o.LayerId == a.Id).SortOrder.Should().Be(2);
        result.Overrides.Single(o => o.LayerId == b.Id).SortOrder.Should().Be(1);

        var rebuilt = LayerLegendTreeBuilder.Build([Source(Coelba, [a, b, c])], result)[0];
        rebuilt.AssetTypes.Select(t => t.AssetType.Name).Should().Equal("C", "A", "B");
    }

    [Theory]
    [InlineData(-5, new[] { "B", "A", "C" })]
    [InlineData(99, new[] { "A", "C", "B" })]
    [InlineData(2, new[] { "A", "C", "B" })]
    public void MoveAssetType_TargetClampedToTheList(int target, string[] expected)
    {
        var (source, a, b, c) = ThreeTypeSource(null);

        var result = LayerScopeEdits.MoveAssetType(null, source, b.Id, target);

        LayerLegendTreeBuilder.Build([Source(null, [a, b, c])], result)[0]
            .AssetTypes.Select(t => t.AssetType.Name).Should().Equal(expected);
    }

    [Fact]
    public void MoveAssetType_UnknownType_ReturnsAnUnchangedCopy()
    {
        var (source, _, _, _) = ThreeTypeSource(null);
        var scope = KernelAndCoelbaScope();

        var result = LayerScopeEdits.MoveAssetType(scope, source, Guid.NewGuid(), 0);

        result.Should().NotBeSameAs(scope);
        Snapshot(result).Should().Be(Snapshot(scope));
    }

    [Fact]
    public void MoveAssetType_OnASilo_KeepsExistingMembersAndNeverTouchesTheKernel()
    {
        var a = Type("A");
        var b = Type("B");
        var scope = new ProjectLayerScope
        {
            Overrides =
            [
                new ProjectLayerOverride { TenantDomain = null, LayerId = a.Id, Visible = false, Selectable = true, SortOrder = 7 },
                new ProjectLayerOverride { TenantDomain = Coelba, LayerId = a.Id, Visible = false, Selectable = false, SortOrder = 0 },
            ],
        };
        var source = BuildSingle(Source(Coelba, [a, b]), scope);
        var before = Snapshot(scope);

        var result = LayerScopeEdits.MoveAssetType(scope, source, b.Id, 0);

        Snapshot(scope).Should().Be(before);
        result.Overrides.Single(o => o.TenantDomain is null).SortOrder.Should().Be(7);
        var coelbaA = result.Overrides.Single(o => string.Equals(o.TenantDomain, Coelba, StringComparison.Ordinal) && o.LayerId == a.Id);
        coelbaA.SortOrder.Should().Be(1);
        coelbaA.Visible.Should().BeFalse();
        coelbaA.Selectable.Should().BeFalse();
        result.Overrides.Single(o => string.Equals(o.TenantDomain, Coelba, StringComparison.Ordinal) && o.LayerId == b.Id).SortOrder.Should().Be(2);
    }

    [Fact]
    public void MoveAssetType_NullSource_Throws()
    {
        var act = () => LayerScopeEdits.MoveAssetType(null, null!, TypeA, 0);

        act.Should().Throw<ArgumentNullException>();
    }

    // ── MoveRule ─────────────────────────────────────────────────────────────

    [Fact]
    public void MoveRule_WritesEveryRulesPriorityOverrideEqualToItsNewIndex()
    {
        var type = Type("Pole");
        var layer = Layer("L");
        var r0 = Rule(type, layer, 10);
        var r1 = Rule(type, layer, 20);
        var r2 = Rule(type, layer, 30);
        var node = BuildSingle(Source(Coelba, [type], [layer], [r0, r1, r2])).AssetTypes[0];

        var result = LayerScopeEdits.MoveRule(null, node, r2.Id, 0);

        result.RuleOverrides.Should().HaveCount(3).And.OnlyContain(r => string.Equals(r.TenantDomain, Coelba, StringComparison.Ordinal) && r.Visible && r.Selectable);
        result.RuleOverrides.Single(r => r.RuleId == r2.Id).PriorityOverride.Should().Be(0);
        result.RuleOverrides.Single(r => r.RuleId == r0.Id).PriorityOverride.Should().Be(1);
        result.RuleOverrides.Single(r => r.RuleId == r1.Id).PriorityOverride.Should().Be(2);

        BuildSingle(Source(Coelba, [type], [layer], [r0, r1, r2]), result).AssetTypes[0].Rules
            .Select(r => r.RuleId).Should().Equal(r2.Id, r0.Id, r1.Id);
    }

    [Theory]
    [InlineData(-3, 0)]
    [InlineData(42, 2)]
    public void MoveRule_TargetClamped(int target, int expectedIndex)
    {
        var type = Type("Pole");
        var layer = Layer("L");
        var rules = new[] { Rule(type, layer, 1), Rule(type, layer, 2), Rule(type, layer, 3) };
        var node = BuildSingle(Source(null, [type], [layer], rules)).AssetTypes[0];

        var result = LayerScopeEdits.MoveRule(null, node, rules[1].Id, target);

        result.RuleOverrides.Single(r => r.RuleId == rules[1].Id).PriorityOverride.Should().Be(expectedIndex);
    }

    [Fact]
    public void MoveRule_UnknownRule_ReturnsAnUnchangedCopy()
    {
        var type = Type("Pole");
        var node = BuildSingle(Source(null, [type])).AssetTypes[0];

        var result = LayerScopeEdits.MoveRule(null, node, Guid.NewGuid(), 0);

        result.RuleOverrides.Should().BeEmpty();
    }

    // ── Solo ─────────────────────────────────────────────────────────────────

    private static (IReadOnlyList<LayerLegendSourceNode> Sources, AssetType A, AssetType B, AssetType SiloA) SoloSources(ProjectLayerScope? scope)
    {
        var a = Type("A");
        var b = Type("B");
        var siloA = new AssetType { Id = a.Id, Name = "A (silo)", AllowedGeometryType = a.AllowedGeometryType };
        var sources = LayerLegendTreeBuilder.Build([Source(null, [a, b]), Source(Coelba, [siloA], kind: LayerLegendSourceKind.Silo)], scope);
        return (sources, a, b, siloA);
    }

    [Fact]
    public void Solo_HidesEveryOtherAssetTypeOfEverySource_AndCreatesNoOverrideForTheSoloedOne()
    {
        var (sources, a, b, _) = SoloSources(null);

        var result = LayerScopeEdits.Solo(null, sources, null, a.Id);

        result.Overrides.Should().HaveCount(2);
        result.Overrides.Should().Contain(o => o.TenantDomain == null && o.LayerId == b.Id && !o.Visible);
        result.Overrides.Should().Contain(o => string.Equals(o.TenantDomain, Coelba, StringComparison.Ordinal) && o.LayerId == a.Id && !o.Visible,
            "the silo's asset type of the same id is a different row");
        result.Overrides.Should().NotContain(o => o.TenantDomain == null && o.LayerId == a.Id);
        LayerScopeEdits.IsSolo(LayerLegendTreeBuilder.Build(
            [Source(null, [a, b]), Source(Coelba, [new AssetType { Id = a.Id, Name = "A (silo)" }])], result), null, a.Id).Should().BeTrue();
    }

    [Fact]
    public void Solo_AHiddenType_ShowsIt()
    {
        var a = Type("A");
        var b = Type("B");
        var scope = new ProjectLayerScope
        {
            Overrides = [new ProjectLayerOverride { LayerId = a.Id, Visible = false, Selectable = true, SortOrder = 3 }],
        };
        var sources = LayerLegendTreeBuilder.Build([Source(null, [a, b])], scope);

        var result = LayerScopeEdits.Solo(scope, sources, null, a.Id);

        var soloed = result.Overrides.Single(o => o.LayerId == a.Id);
        soloed.Visible.Should().BeTrue();
        soloed.SortOrder.Should().Be(3);
        result.Overrides.Single(o => o.LayerId == b.Id).Visible.Should().BeFalse();
    }

    [Fact]
    public void Solo_Toggle_RestoresVisibility()
    {
        var a = Type("A");
        var b = Type("B");
        var c = Type("C");
        IReadOnlyList<LayerLegendSourceNode> Tree(ProjectLayerScope? s) =>
            LayerLegendTreeBuilder.Build([Source(null, [a, b]), Source(Coelba, [c], kind: LayerLegendSourceKind.Silo)], s);

        var soloed = LayerScopeEdits.Solo(null, Tree(null), null, a.Id);
        LayerScopeEdits.IsSolo(Tree(soloed), null, a.Id).Should().BeTrue();

        var unsoloed = LayerScopeEdits.Solo(soloed, Tree(soloed), null, a.Id);

        LayerScopeEdits.IsSolo(Tree(unsoloed), null, a.Id).Should().BeFalse();
        Tree(unsoloed).SelectMany(s => s.AssetTypes).Should().OnlyContain(t => t.Visible);
    }

    [Fact]
    public void IsSolo_SoloedTypeHidden_IsFalse()
    {
        var a = Type("A");
        var b = Type("B");
        var scope = new ProjectLayerScope
        {
            Overrides =
            [
                new ProjectLayerOverride { LayerId = a.Id, Visible = false, Selectable = true },
                new ProjectLayerOverride { LayerId = b.Id, Visible = false, Selectable = true },
            ],
        };

        LayerScopeEdits.IsSolo(LayerLegendTreeBuilder.Build([Source(null, [a, b])], scope), null, a.Id).Should().BeFalse();
    }

    [Fact]
    public void IsSolo_OnlyTypeVisible_IsTrue_ButNotForTheSiloRowOfTheSameId()
    {
        var a = Type("A");
        var scope = new ProjectLayerScope
        {
            Overrides = [new ProjectLayerOverride { TenantDomain = Coelba, LayerId = a.Id, Visible = false, Selectable = true }],
        };
        var sources = LayerLegendTreeBuilder.Build([Source(null, [a]), Source(Coelba, [a], kind: LayerLegendSourceKind.Silo)], scope);

        LayerScopeEdits.IsSolo(sources, null, a.Id).Should().BeTrue();
        LayerScopeEdits.IsSolo(sources, Coelba, a.Id).Should().BeFalse();
    }

    // ── Resets ───────────────────────────────────────────────────────────────

    [Fact]
    public void ResetAssetType_KeepsTheOrder_DropsStyleVisibilityRulesAndClassification_ForThatTenantOnly()
    {
        var scope = KernelAndCoelbaScope();
        scope.Overrides[0].Visible = false;
        scope.Overrides[0].Selectable = false;
        scope.Overrides[0].Style = new ProjectStyleOverride { Weight = 9 };
        var before = Snapshot(scope);

        var result = LayerScopeEdits.ResetAssetType(scope, null, TypeA);

        Snapshot(scope).Should().Be(before);
        var kernel = result.Overrides.Single(o => o.TenantDomain is null);
        kernel.SortOrder.Should().Be(4);
        kernel.Visible.Should().BeTrue();
        kernel.Selectable.Should().BeTrue();
        kernel.Style.Should().BeNull();
        result.RuleOverrides.Should().NotContain(r => r.TenantDomain == null, "a rule override without a priority is dropped");
        result.Classifications.Should().NotContain(c => c.TenantDomain == null);

        result.Overrides.Single(o => string.Equals(o.TenantDomain, Coelba, StringComparison.Ordinal)).Should().BeEquivalentTo(scope.Overrides[1]);
        result.RuleOverrides.Single(r => string.Equals(r.TenantDomain, Coelba, StringComparison.Ordinal)).Should().BeEquivalentTo(scope.RuleOverrides[1]);
        result.Classifications.Single(c => string.Equals(c.TenantDomain, Coelba, StringComparison.Ordinal)).Should().BeEquivalentTo(scope.Classifications[1]);
    }

    [Fact]
    public void ResetAssetType_AnOverrideWithoutAnOrder_IsRemoved_AndARulesPriorityStays()
    {
        var scope = KernelAndCoelbaScope();
        scope.RuleOverrides[1].Selectable = false;
        scope.RuleOverrides[1].StyleOverride = new ProjectStyleOverride { Color = "#000000" };

        var result = LayerScopeEdits.ResetAssetType(scope, "Coelba.Local", TypeA);

        result.Overrides.Should().ContainSingle().Which.TenantDomain.Should().BeNull();
        var rule = result.RuleOverrides.Single(r => string.Equals(r.TenantDomain, Coelba, StringComparison.Ordinal));
        rule.PriorityOverride.Should().Be(2);
        rule.Visible.Should().BeTrue();
        rule.Selectable.Should().BeTrue();
        rule.StyleOverride.Should().BeNull();
        result.Classifications.Should().ContainSingle().Which.TenantDomain.Should().BeNull();
    }

    [Fact]
    public void ResetAssetType_DropsItsLabels_ForThatTenantOnly()
    {
        var scope = KernelAndCoelbaScope();
        scope.Labels.Add(new ProjectLabelConfig { TenantDomain = Coelba, AssetTypeId = TypeA, Enabled = true, TextField = "name" });
        scope.Labels.Add(new ProjectLabelConfig { TenantDomain = Coelba, AssetTypeId = TypeA, Enabled = false, TextField = "code" });
        scope.Labels.Add(new ProjectLabelConfig { TenantDomain = null, AssetTypeId = TypeA, Enabled = true, TextField = "name" });
        scope.Labels.Add(new ProjectLabelConfig { TenantDomain = Coelba, AssetTypeId = RuleA, Enabled = true, TextField = "name" });
        var before = Snapshot(scope);

        var result = LayerScopeEdits.ResetAssetType(scope, "COELBA.local", TypeA);

        Snapshot(scope).Should().Be(before);
        result.Labels.Should().HaveCount(2);
        result.Labels.Should().ContainSingle(l => l.TenantDomain == null && l.AssetTypeId == TypeA);
        result.Labels.Should().ContainSingle(l => l.AssetTypeId == RuleA, "another asset type's label stays");
    }

    [Fact]
    public void ResetAssetType_NothingToReset_ReturnsAnEquivalentCopy()
    {
        var scope = KernelAndCoelbaScope();

        var result = LayerScopeEdits.ResetAssetType(scope, "cemig.local", TypeA);

        Snapshot(result).Should().Be(Snapshot(scope));
    }

    [Fact]
    public void ResetRule_WithoutPriority_RemovesIt_WithPriority_KeepsOnlyThePriority()
    {
        var scope = KernelAndCoelbaScope();
        var before = Snapshot(scope);

        var kernel = LayerScopeEdits.ResetRule(scope, null, TypeA, RuleA);
        var coelba = LayerScopeEdits.ResetRule(scope, Coelba, TypeA, RuleA);

        Snapshot(scope).Should().Be(before);
        kernel.RuleOverrides.Should().ContainSingle().Which.TenantDomain.Should().Be(Coelba);
        var kept = coelba.RuleOverrides.Single(r => string.Equals(r.TenantDomain, Coelba, StringComparison.Ordinal));
        kept.PriorityOverride.Should().Be(2);
        kept.Visible.Should().BeTrue();
        coelba.RuleOverrides.Single(r => r.TenantDomain is null).Visible.Should().BeFalse();
    }

    [Fact]
    public void ResetRule_NoOverride_ReturnsAnEquivalentCopy()
    {
        var scope = KernelAndCoelbaScope();

        Snapshot(LayerScopeEdits.ResetRule(scope, null, TypeA, Guid.NewGuid())).Should().Be(Snapshot(scope));
    }

    [Fact]
    public void ResetClass_MakesItVisibleAndSelectable()
    {
        var scope = KernelAndCoelbaScope();
        scope.Classifications[1].Classes[1].Visible = false;
        scope.Classifications[1].Classes[1].Selectable = false;

        var result = LayerScopeEdits.ResetClass(scope, Coelba, TypeA, 1);

        var cls = result.Classifications.Single(c => string.Equals(c.TenantDomain, Coelba, StringComparison.Ordinal)).Classes[1];
        cls.Visible.Should().BeTrue();
        cls.Selectable.Should().BeTrue();
        scope.Classifications[1].Classes[1].Visible.Should().BeFalse("the input is untouched");
    }

    [Fact]
    public void ResetClass_NoSuchClass_ReturnsAnEquivalentCopy()
    {
        var scope = KernelAndCoelbaScope();

        Snapshot(LayerScopeEdits.ResetClass(scope, Coelba, TypeA, 5)).Should().Be(Snapshot(scope));
    }
}
