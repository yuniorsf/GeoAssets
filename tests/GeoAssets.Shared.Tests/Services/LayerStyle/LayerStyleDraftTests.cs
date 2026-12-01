using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerStyle;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerStyle;

/// <summary>
/// XD01-506 — <see cref="LayerStyleDraft"/>: an isolated deep copy of one tenant's asset-type style, rule priorities/styles,
/// classification and labels; <see cref="LayerStyleDraft.MergeInto"/> writes them over the latest scope keeping the legend's
/// visibility, selectability and draw order and dropping overrides left with nothing to say;
/// <see cref="LayerStyleDraft.MoveRule"/> and <see cref="LayerStyleDraft.AfterPromotion"/>.
/// </summary>
public sealed class LayerStyleDraftTests
{
    private const string Coelba = StyleFixtures.Coelba;
    private readonly StyleFixtures _f = new();

    private ProjectClassificationScheme Scheme(string? tenant) => new()
    {
        TenantDomain = tenant,
        AssetTypeId = _f.Pole.Id,
        FieldName = "material",
        Method = ProjectClassificationMethod.UniqueValues,
        PaletteId = LayerStylePalettes.Set2Id,
        Classes = [new ProjectClassificationClass { Value = "wood", Label = "wood", Color = "#66c2a5", Visible = false }],
    };

    private ProjectLayerScope FullScope(string? tenant) => new()
    {
        Overrides = [new ProjectLayerOverride { TenantDomain = tenant, LayerId = _f.Pole.Id, Style = new ProjectStyleOverride { Color = "#123456" } }],
        RuleOverrides =
        [
            new ProjectRuleOverride
            {
                TenantDomain = tenant, AssetTypeId = _f.Pole.Id, RuleId = _f.WoodRule.Id, PriorityOverride = 5,
                StyleOverride = new ProjectStyleOverride { Weight = 4 },
            },
        ],
        Classifications = [Scheme(tenant)],
        Labels = [new ProjectLabelConfig { TenantDomain = tenant, AssetTypeId = _f.Pole.Id, Enabled = true, TextField = "name" }],
    };

    // ── From ─────────────────────────────────────────────────────────────────

    [Fact]
    public void From_NoScope_HasEmptyOverrides_RulesInCatalogPriorityOrder_AndAnEmptyLabel()
    {
        var draft = _f.Draft();

        draft.TenantDomain.Should().BeNull();
        draft.AssetTypeId.Should().Be(_f.Pole.Id);
        draft.LayerStyle.Should().BeEquivalentTo(new ProjectStyleOverride());
        draft.Rules.Select(r => r.RuleId).Should().Equal([_f.WoodRule.Id, _f.SteelRule.Id], "the Cable's rule is not the Pole's");
        draft.Rules.Should().OnlyContain(r => r.PriorityOverride == null && r.EffectivePriority == r.Rule.Priority);
        draft.Classification.Should().BeNull();
        draft.Label.Enabled.Should().BeFalse();
        draft.Label.AssetTypeId.Should().Be(_f.Pole.Id);
    }

    [Fact]
    public void From_CopiesTheTenantsEntries_AsDeepCopies_OrderedByEffectivePriority()
    {
        var scope = FullScope(Coelba);

        var draft = _f.Draft(scope, $"  {Coelba} ");

        draft.TenantDomain.Should().Be(Coelba, "the tenant is normalized");
        draft.LayerStyle.Color.Should().Be("#123456");
        draft.LayerStyle.Should().NotBeSameAs(scope.Overrides[0].Style);
        draft.Rules.Select(r => r.RuleId).Should().Equal([_f.SteelRule.Id, _f.WoodRule.Id], "Wood's priority is overridden to 5");
        var wood = draft.Rules[1];
        wood.PriorityOverride.Should().Be(5);
        wood.EffectivePriority.Should().Be(5);
        wood.Style.Weight.Should().Be(4);
        wood.Style.Should().NotBeSameAs(scope.RuleOverrides[0].StyleOverride);
        draft.Classification.Should().BeEquivalentTo(scope.Classifications[0]);
        draft.Classification.Should().NotBeSameAs(scope.Classifications[0]);
        draft.Label.TextField.Should().Be("name");
        draft.Label.Should().NotBeSameAs(scope.Labels[0]);

        draft.LayerStyle.Color = "#000000";
        wood.Style.Weight = 9;
        draft.Classification!.Classes[0].Color = "#ffffff";
        draft.Label.TextField = "changed";
        scope.Overrides[0].Style!.Color.Should().Be("#123456", "the draft never edits the scope's own objects");
        scope.RuleOverrides[0].StyleOverride!.Weight.Should().Be(4);
        scope.Classifications[0].Classes[0].Color.Should().Be("#66c2a5");
        scope.Labels[0].TextField.Should().Be("name");
    }

    [Fact]
    public void From_IgnoresAnotherTenantsEntries()
    {
        var draft = _f.Draft(FullScope(Coelba), tenant: null);

        draft.LayerStyle.Color.Should().BeNull();
        draft.Rules.Should().OnlyContain(r => r.PriorityOverride == null);
        draft.Classification.Should().BeNull();
        draft.Label.Enabled.Should().BeFalse();
    }

    [Fact]
    public void From_NullRules_Throws()
    {
        var act = () => LayerStyleDraft.From(null, null, _f.Pole.Id, null!);

        act.Should().Throw<ArgumentNullException>();
    }

    // ── MoveRule ─────────────────────────────────────────────────────────────

    [Fact]
    public void MoveRule_ReordersAndGivesEveryRuleItsNewPosition()
    {
        var third = new LayerRule { Id = Guid.NewGuid(), AssetTypeId = _f.Pole.Id, LayerId = _f.Wood.Id, Priority = 3 };
        var draft = LayerStyleDraft.From(null, null, _f.Pole.Id, [_f.WoodRule, _f.SteelRule, third]);

        draft.MoveRule(third.Id, 0).Should().BeTrue();

        draft.Rules.Select(r => r.RuleId).Should().Equal(third.Id, _f.WoodRule.Id, _f.SteelRule.Id);
        draft.Rules.Select(r => r.PriorityOverride).Should().Equal(0, 1, 2);
    }

    [Fact]
    public void MoveRule_PastTheEnd_IsClampedToLast()
    {
        var draft = _f.Draft();

        draft.MoveRule(_f.WoodRule.Id, 99).Should().BeTrue();

        draft.Rules.Select(r => r.RuleId).Should().Equal(_f.SteelRule.Id, _f.WoodRule.Id);
    }

    [Fact]
    public void MoveRule_UnknownRule_ReturnsFalse_AndChangesNothing()
    {
        var draft = _f.Draft();

        draft.MoveRule(Guid.NewGuid(), 0).Should().BeFalse();

        draft.Rules.Select(r => r.RuleId).Should().Equal(_f.WoodRule.Id, _f.SteelRule.Id);
        draft.Rules.Should().OnlyContain(r => r.PriorityOverride == null);
    }

    // ── MergeInto ────────────────────────────────────────────────────────────

    [Fact]
    public void MergeInto_NullScope_WritesTypeStyleRulesClassificationAndLabel()
    {
        var draft = _f.Draft(tenant: Coelba);
        draft.LayerStyle.Color = "#abcdef";
        draft.Rules[1].Style.Weight = 5;
        draft.MoveRule(_f.SteelRule.Id, 0);
        draft.Classification = Scheme(tenant: null);
        draft.Label.Enabled = true;
        draft.Label.TextField = "  name ";
        draft.Label.RotationField = "   ";

        var merged = draft.MergeInto(null);

        var layer = merged.Overrides.Should().ContainSingle().Subject;
        layer.TenantDomain.Should().Be(Coelba);
        layer.LayerId.Should().Be(_f.Pole.Id);
        layer.Visible.Should().BeTrue();
        layer.Selectable.Should().BeTrue();
        layer.Style!.Color.Should().Be("#abcdef");
        merged.RuleOverrides.Should().HaveCount(2);
        merged.RuleOverrides.Single(r => r.RuleId == _f.SteelRule.Id).Should().Match<ProjectRuleOverride>(r =>
            r.PriorityOverride == 0 && r.StyleOverride!.Weight == 5 && r.TenantDomain == Coelba && r.AssetTypeId == _f.Pole.Id);
        merged.RuleOverrides.Single(r => r.RuleId == _f.WoodRule.Id).Should().Match<ProjectRuleOverride>(r =>
            r.PriorityOverride == 1 && r.StyleOverride == null);
        var scheme = merged.Classifications.Should().ContainSingle().Subject;
        scheme.TenantDomain.Should().Be(Coelba, "the stored scheme takes the draft's tenant");
        scheme.Should().NotBeSameAs(draft.Classification);
        var label = merged.Labels.Should().ContainSingle().Subject;
        label.TextField.Should().Be("name");
        label.RotationField.Should().BeNull();
        label.Should().NotBeSameAs(draft.Label);
    }

    [Fact]
    public void MergeInto_KeepsTheLatestScopesLegendToggles_AndNeverMutatesIt()
    {
        var draft = _f.Draft();
        draft.LayerStyle.Weight = 7;
        draft.Rules[0].Style.Color = "#00ff00";
        var latest = new ProjectLayerScope
        {
            Overrides = [new ProjectLayerOverride { LayerId = _f.Pole.Id, Visible = false, Selectable = false, SortOrder = 3 }],
            RuleOverrides = [new ProjectRuleOverride { AssetTypeId = _f.Pole.Id, RuleId = _f.WoodRule.Id, Visible = false, Selectable = false }],
        };

        var merged = draft.MergeInto(latest);

        merged.Overrides.Should().ContainSingle().Which.Should().Match<ProjectLayerOverride>(o =>
            !o.Visible && !o.Selectable && o.SortOrder == 3 && o.Style!.Weight == 7);
        merged.RuleOverrides.Should().ContainSingle().Which.Should().Match<ProjectRuleOverride>(r =>
            !r.Visible && !r.Selectable && r.StyleOverride!.Color == "#00ff00");
        latest.Overrides[0].Style.Should().BeNull();
        latest.RuleOverrides[0].StyleOverride.Should().BeNull();
    }

    [Fact]
    public void MergeInto_RemovesOverridesLeftWithNothingToSay()
    {
        var scope = FullScope(null);
        var draft = _f.Draft(scope);
        LayerStyleOverrides.Clear(draft.LayerStyle);
        draft.LayerStyle.Color = "   ";
        foreach (var rule in draft.Rules)
        {
            LayerStyleOverrides.Clear(rule.Style);
            rule.PriorityOverride = null;
        }

        var merged = draft.MergeInto(scope);

        merged.Overrides.Should().BeEmpty("a blank color inherits and the override has no toggle to keep");
        merged.RuleOverrides.Should().BeEmpty();
    }

    [Fact]
    public void MergeInto_KeepsAnOverrideStillHoldingALegendToggle_WithoutItsStyle()
    {
        var scope = new ProjectLayerScope
        {
            Overrides = [new ProjectLayerOverride { LayerId = _f.Pole.Id, Visible = false, Style = new ProjectStyleOverride { Color = "#123456" } }],
            RuleOverrides =
            [
                new ProjectRuleOverride
                {
                    AssetTypeId = _f.Pole.Id, RuleId = _f.WoodRule.Id, Selectable = false, StyleOverride = new ProjectStyleOverride { Weight = 1 },
                },
            ],
        };
        var draft = _f.Draft(scope);
        LayerStyleOverrides.Clear(draft.LayerStyle);
        LayerStyleOverrides.Clear(draft.Rules[0].Style);

        var merged = draft.MergeInto(scope);

        merged.Overrides.Should().ContainSingle().Which.Should().Match<ProjectLayerOverride>(o => !o.Visible && o.Style == null);
        merged.RuleOverrides.Should().ContainSingle().Which.Should().Match<ProjectRuleOverride>(r => !r.Selectable && r.StyleOverride == null);
    }

    [Fact]
    public void MergeInto_NoClassification_RemovesOnlyThisTenantsAndTypesScheme()
    {
        var other = Scheme(null);
        other.AssetTypeId = _f.Cable.Id;
        var scope = new ProjectLayerScope { Classifications = [Scheme(null), Scheme(Coelba), other] };
        var draft = _f.Draft(scope);
        draft.Classification = null;

        var merged = draft.MergeInto(scope);

        merged.Classifications.Should().HaveCount(2);
        merged.Classifications.Should().Contain(c => c.TenantDomain == Coelba && c.AssetTypeId == _f.Pole.Id);
        merged.Classifications.Should().Contain(c => c.AssetTypeId == _f.Cable.Id);
    }

    [Fact]
    public void MergeInto_DisabledLabel_IsWrittenOnlyWhenTheScopeHadOne()
    {
        _f.Draft().MergeInto(null).Labels.Should().BeEmpty("a label never enabled is not stored");

        var scope = FullScope(null);
        var draft = _f.Draft(scope);
        draft.Label.Enabled = false;

        draft.MergeInto(scope).Labels.Should().ContainSingle().Which.Enabled.Should().BeFalse("a disabled label the scope had is kept");
    }

    [Fact]
    public void MergeInto_LeavesOtherTenantsEntriesAlone()
    {
        var scope = FullScope(Coelba);
        var draft = _f.Draft(scope);
        draft.LayerStyle.Color = "#000000";

        var merged = draft.MergeInto(scope);

        merged.Overrides.Should().HaveCount(2);
        merged.Overrides.Single(o => string.Equals(o.TenantDomain, Coelba, StringComparison.Ordinal)).Style!.Color.Should().Be("#123456");
        merged.RuleOverrides.Should().ContainSingle().Which.TenantDomain.Should().Be(Coelba);
        merged.Classifications.Should().ContainSingle().Which.TenantDomain.Should().Be(Coelba);
        merged.Labels.Should().ContainSingle().Which.TenantDomain.Should().Be(Coelba);
    }

    [Fact]
    public void MergeInto_ThenFrom_RoundTripsTheDraft()
    {
        var scope = FullScope(Coelba);
        var draft = _f.Draft(scope, Coelba);
        draft.LayerStyle.OffsetX = 2;
        draft.MoveRule(_f.WoodRule.Id, 0);

        var again = _f.Draft(draft.MergeInto(scope), Coelba);

        again.LayerStyle.Should().BeEquivalentTo(draft.LayerStyle);
        again.Rules.Select(r => (r.RuleId, r.PriorityOverride)).Should().Equal(draft.Rules.Select(r => (r.RuleId, r.PriorityOverride)));
        again.Rules.Select(r => r.Style).Should().BeEquivalentTo(draft.Rules.Select(r => r.Style));
        again.Classification.Should().BeEquivalentTo(draft.Classification);
        again.Label.Should().BeEquivalentTo(draft.Label);
    }

    // ── AfterPromotion ───────────────────────────────────────────────────────

    [Fact]
    public void AfterPromotion_DropsPromotedMembersAndPriorities_AndFollowsReplacements()
    {
        var source = _f.KernelSource();
        var draft = LayerStyleDraft.From(null, null, _f.Pole.Id, source.Rules);
        draft.LayerStyle.Color = "#111111";
        draft.LayerStyle.OffsetX = 3;
        var wood = draft.Rules.Single(r => r.RuleId == _f.WoodRule.Id);
        wood.Style.Weight = 6;
        wood.Style.RotationAngle = 45;
        draft.MoveRule(_f.SteelRule.Id, 0);
        var plan = LayerCatalogPromotion.Plan(source, draft);

        draft.AfterPromotion(plan);

        draft.LayerStyle.Color.Should().BeNull();
        draft.LayerStyle.OffsetX.Should().Be(3, "offsets have no catalog member and stay Project overrides");
        draft.Rules.Should().OnlyContain(r => r.PriorityOverride == null);
        draft.Rules.Select(r => r.RuleId).Should().Equal(plan.RuleIdMap[_f.SteelRule.Id], plan.RuleIdMap[_f.WoodRule.Id]);
        var newWood = draft.Rules[1];
        newWood.Rule.Should().BeSameAs(plan.AddRules.Single(r => r.Id == plan.RuleIdMap[_f.WoodRule.Id]));
        newWood.Style.Weight.Should().BeNull();
        newWood.Style.RotationAngle.Should().Be(45);
    }

    [Fact]
    public void AfterPromotion_NullPlan_Throws()
    {
        var act = () => _f.Draft().AfterPromotion(null!);

        act.Should().Throw<ArgumentNullException>();
    }
}
