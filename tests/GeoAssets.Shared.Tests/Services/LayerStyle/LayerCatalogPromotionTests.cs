using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Services.LayerLegend;
using GeoAssets.Shared.Services.LayerStyle;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerStyle;

/// <summary>
/// XD01-506 — <see cref="LayerCatalogPromotion"/>: only catalog members are promoted; a restyled rule is replaced by a new
/// rule on a new layer (conditions kept), a re-prioritized one on its own layer; a changed asset-type style restyles every
/// rule and adds a last catch-all rule; <see cref="LayerCatalogPromotion.RemapScope"/> moves rule overrides to the
/// replacements.
/// </summary>
public sealed class LayerCatalogPromotionTests
{
    private const string Coelba = StyleFixtures.Coelba;
    private readonly StyleFixtures _f = new();

    private (LayerStyleSource Source, LayerStyleDraft Draft) Arrange()
    {
        var source = _f.KernelSource();
        return (source, LayerStyleDraft.From(null, null, _f.Pole.Id, source.Rules));
    }

    private static LayerStyleRuleDraft RuleOf(LayerStyleDraft draft, LayerRule rule) => draft.Rules.Single(r => r.RuleId == rule.Id);

    [Fact]
    public void RequiredPermissions_AreEditAndDelete()
    {
        LayerCatalogPromotion.RequiredPermissions.Should().Equal("features:edit", "features:delete");
    }

    [Fact]
    public void Plan_NothingChanged_IsEmpty()
    {
        var (source, draft) = Arrange();
        RuleOf(draft, _f.WoodRule).PriorityOverride = _f.WoodRule.Priority;
        draft.LayerStyle.OffsetX = 4;
        draft.LayerStyle.RotationField = "heading";
        RuleOf(draft, _f.SteelRule).Style.LineOffset = 2;

        var plan = LayerCatalogPromotion.Plan(source, draft);

        plan.IsEmpty.Should().BeTrue("offsets, rotation and an unchanged priority are not catalog changes");
        plan.RuleIdMap.Should().BeEmpty();
    }

    [Fact]
    public void Plan_APriorityOnlyChange_ReplacesTheRuleOnItsOwnLayer()
    {
        var (source, draft) = Arrange();
        RuleOf(draft, _f.WoodRule).PriorityOverride = 7;

        var plan = LayerCatalogPromotion.Plan(source, draft);

        plan.AddLayers.Should().BeEmpty();
        var replacement = plan.AddRules.Should().ContainSingle().Subject;
        replacement.Id.Should().NotBe(_f.WoodRule.Id);
        replacement.AssetTypeId.Should().Be(_f.Pole.Id);
        replacement.LayerId.Should().Be(_f.Wood.Id);
        replacement.Priority.Should().Be(7);
        replacement.Conditions.Should().BeEquivalentTo(_f.WoodRule.Conditions);
        replacement.Conditions[0].Should().NotBeSameAs(_f.WoodRule.Conditions[0]);
        plan.DeleteRuleIds.Should().Equal(_f.WoodRule.Id);
        plan.RuleIdMap.Should().Equal(new Dictionary<Guid, Guid> { [_f.WoodRule.Id] = replacement.Id });
    }

    [Fact]
    public void Plan_ARestyledRule_IsReplacedOnANewLayer_OfItsLayersStyleWithTheOverride()
    {
        var (source, draft) = Arrange();
        RuleOf(draft, _f.SteelRule).Style.Color = "#00ff00";

        var plan = LayerCatalogPromotion.Plan(source, draft);

        var layer = plan.AddLayers.Should().ContainSingle().Subject;
        layer.Id.Should().NotBe(_f.Steel.Id);
        layer.Name.Should().Be("Pole · Steel");
        layer.Should().BeEquivalentTo(_f.Steel, o => o.Excluding(l => l.Id).Excluding(l => l.Name).Excluding(l => l.Color));
        layer.Color.Should().Be("#00ff00");
        var rule = plan.AddRules.Should().ContainSingle().Subject;
        rule.LayerId.Should().Be(layer.Id);
        rule.Priority.Should().Be(_f.SteelRule.Priority);
        plan.DeleteRuleIds.Should().Equal(_f.SteelRule.Id);
    }

    [Fact]
    public void Plan_AChangedTypeStyle_RestylesEveryRule_AndAddsALastCatchAll()
    {
        var (source, draft) = Arrange();
        draft.LayerStyle.Weight = 9;
        RuleOf(draft, _f.WoodRule).Style.Color = "#0000ff";

        var plan = LayerCatalogPromotion.Plan(source, draft);

        plan.AddLayers.Should().HaveCount(3);
        plan.AddLayers.Should().OnlyContain(l => l.Weight == 9);
        plan.AddLayers[0].Color.Should().Be("#0000ff", "the rule's override is laid over the type's");
        plan.AddLayers[1].Color.Should().Be(_f.Steel.Color);
        var fallbackLayer = plan.AddLayers[2];
        fallbackLayer.Name.Should().Be("Pole · Wood", "the asset type's default layer is the fallback's base");
        fallbackLayer.Color.Should().Be(_f.Wood.Color);
        plan.AddRules.Should().HaveCount(3);
        var catchAll = plan.AddRules[2];
        catchAll.LayerId.Should().Be(fallbackLayer.Id);
        catchAll.Conditions.Should().BeEmpty();
        catchAll.Priority.Should().Be(_f.SteelRule.Priority + 1, "it is evaluated after every rule");
        plan.DeleteRuleIds.Should().BeEquivalentTo([_f.WoodRule.Id, _f.SteelRule.Id]);
        plan.RuleIdMap.Keys.Should().BeEquivalentTo([_f.WoodRule.Id, _f.SteelRule.Id]);
    }

    [Fact]
    public void Plan_AChangedTypeStyle_WithoutRulesOrDefaultLayer_AddsOnlyTheCatchAll_OnTheTypesDefaultStyle()
    {
        var bare = new AssetType { Id = Guid.NewGuid(), Name = "Area", AllowedGeometryType = null, Color = "#123456" };
        var source = new LayerStyleSource(_f.Plain(), LayerLegendSourceKind.Other, null, bare, [], [], null);
        var draft = LayerStyleDraft.From(null, null, bare.Id, []);
        draft.LayerStyle.FillOpacity = 0.9;

        var plan = LayerCatalogPromotion.Plan(source, draft);

        var layer = plan.AddLayers.Should().ContainSingle().Subject;
        layer.Should().Match<Layer>(l =>
            l.GeometryType == GeometryType.Polygon && l.Color == "#123456" && l.FillColor == "#123456"
            && l.FillOpacity == 0.9 && l.Weight == 3 && l.Radius == 8);
        plan.AddRules.Should().ContainSingle().Which.Priority.Should().Be(0);
        plan.DeleteRuleIds.Should().BeEmpty();
    }

    [Fact]
    public void Plan_ARuleWhoseLayerIsGone_IsRestyledFromTheDefaultLayer()
    {
        var orphan = new LayerRule { Id = Guid.NewGuid(), AssetTypeId = _f.Pole.Id, LayerId = Guid.NewGuid(), Priority = 4 };
        var source = _f.KernelSource() with { Rules = [orphan] };
        var draft = LayerStyleDraft.From(null, null, _f.Pole.Id, [orphan]);
        draft.Rules[0].Style.Radius = 11;

        var plan = LayerCatalogPromotion.Plan(source, draft);

        plan.AddLayers.Should().ContainSingle().Which.Should().Match<Layer>(l => l.Name == "Pole · Wood" && l.Radius == 11);
    }

    [Fact]
    public void Plan_NullArguments_Throw()
    {
        var (source, draft) = Arrange();

        FluentActions.Invoking(() => LayerCatalogPromotion.Plan(null!, draft)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => LayerCatalogPromotion.Plan(source, null!)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void DefaultLayer_IsTheTypesColor_3px_Radius8_35PercentFill()
    {
        var type = new AssetType { Name = "Cable", AllowedGeometryType = GeometryType.LineString, Color = "#abcdef" };

        LayerCatalogPromotion.DefaultLayer(type).Should().BeEquivalentTo(
            new Layer { Name = "Cable", GeometryType = GeometryType.LineString, Color = "#abcdef", FillColor = "#abcdef", FillOpacity = 0.35, Weight = 3, Radius = 8 },
            o => o.Excluding(l => l.Id));
        FluentActions.Invoking(() => LayerCatalogPromotion.DefaultLayer(null!)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Styled_RuleOverTypeOverBase_BlankStringsInherit_ABlankDashIsSolid()
    {
        var type = new ProjectStyleOverride { Color = "#111111", FillColor = "#222222", Weight = 5, DashArray = "8, 6", IconUrl = "type.svg" };
        var rule = new ProjectStyleOverride { Color = "  ", FillColor = " #333333 ", Radius = 12, DashArray = "", IconUrl = "" };

        var layer = LayerCatalogPromotion.Styled(_f.Wood, _f.Pole, type, rule);

        layer.Id.Should().NotBe(_f.Wood.Id);
        layer.GeometryType.Should().Be(_f.Wood.GeometryType);
        layer.Color.Should().Be("#111111", "a blank rule color falls back to the type's");
        layer.FillColor.Should().Be("#333333");
        layer.FillOpacity.Should().Be(_f.Wood.FillOpacity);
        layer.Weight.Should().Be(5);
        layer.Radius.Should().Be(12);
        layer.DashArray.Should().BeNull("the rule's blank dash means solid");
        layer.IconUrl.Should().Be("type.svg");

        LayerCatalogPromotion.Styled(_f.Wood, _f.Pole, type, null).DashArray.Should().Be("8, 6");
        LayerCatalogPromotion.Styled(_f.Wood, _f.Pole, null, null).Should().BeEquivalentTo(_f.Wood, o => o.Excluding(l => l.Id).Excluding(l => l.Name));
    }

    [Fact]
    public void Styled_NullArguments_Throw()
    {
        FluentActions.Invoking(() => LayerCatalogPromotion.Styled(null!, _f.Pole, null, null)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => LayerCatalogPromotion.Styled(_f.Wood, null!, null, null)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void RemapScope_MovesTheTenantsRuleOverridesOfTheType_ToTheReplacements()
    {
        var replacement = Guid.NewGuid();
        var scope = new ProjectLayerScope
        {
            RuleOverrides =
            [
                new ProjectRuleOverride { TenantDomain = Coelba, AssetTypeId = _f.Pole.Id, RuleId = _f.WoodRule.Id, Visible = false },
                new ProjectRuleOverride { TenantDomain = null, AssetTypeId = _f.Pole.Id, RuleId = _f.WoodRule.Id, Visible = false },
                new ProjectRuleOverride { TenantDomain = Coelba, AssetTypeId = _f.Cable.Id, RuleId = _f.WoodRule.Id },
                new ProjectRuleOverride { TenantDomain = Coelba, AssetTypeId = _f.Pole.Id, RuleId = _f.SteelRule.Id },
            ],
        };

        var remapped = LayerCatalogPromotion.RemapScope(scope, "COELBA.local", _f.Pole.Id, new Dictionary<Guid, Guid> { [_f.WoodRule.Id] = replacement });

        remapped.RuleOverrides.Select(r => r.RuleId).Should().Equal(replacement, _f.WoodRule.Id, _f.WoodRule.Id, _f.SteelRule.Id);
        remapped.RuleOverrides[0].Visible.Should().BeFalse("its toggles follow the replacement");
        scope.RuleOverrides[0].RuleId.Should().Be(_f.WoodRule.Id, "the input scope is not mutated");
    }

    [Fact]
    public void RemapScope_NullScope_IsEmpty_NullMapThrows()
    {
        LayerCatalogPromotion.RemapScope(null, null, _f.Pole.Id, new Dictionary<Guid, Guid>()).RuleOverrides.Should().BeEmpty();
        FluentActions.Invoking(() => LayerCatalogPromotion.RemapScope(null, null, _f.Pole.Id, null!)).Should().Throw<ArgumentNullException>();
    }
}
