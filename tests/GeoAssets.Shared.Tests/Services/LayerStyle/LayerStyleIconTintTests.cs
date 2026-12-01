using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerStyle;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerStyle;

/// <summary>
/// XD01-510 — the style drawer's overrides carry the icon tint: <see cref="LayerStyleOverrides"/> copies it, keeps a
/// tint-only override (<c>false</c> included), clears it with the catalog members and counts it as one; a promotion to the
/// catalog (<see cref="LayerCatalogPromotion"/>) bakes it into the new layers — the rule's over the type's over the base
/// layer's — and a tint-only change is a promotion.
/// </summary>
public sealed class LayerStyleIconTintTests
{
    private readonly StyleFixtures _f = new();

    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public void Copy_CarriesTheTint(bool? tint) =>
        LayerStyleOverrides.Copy(new ProjectStyleOverride { IconTint = tint, IconUrl = "a.svg" }).IconTint.Should().Be(tint);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Normalize_ATintOnlyOverride_IsKept(bool tint)
    {
        var normalized = LayerStyleOverrides.Normalize(new ProjectStyleOverride { IconTint = tint, Color = " ", IconUrl = "" });

        normalized.Should().NotBeNull();
        normalized!.IconTint.Should().Be(tint);
        normalized.Color.Should().BeNull();
        normalized.IconUrl.Should().BeNull();
    }

    [Fact]
    public void Normalize_NoTint_NothingElse_IsNull() =>
        LayerStyleOverrides.Normalize(new ProjectStyleOverride { IconTint = null, Color = "  " }).Should().BeNull();

    [Fact]
    public void Clear_AndClearCatalogMembers_DropTheTint_ButKeepOffsetAndRotation()
    {
        var all = new ProjectStyleOverride { IconTint = true, OffsetX = 2 };
        var catalog = new ProjectStyleOverride { IconTint = false, OffsetX = 2, RotationAngle = 30 };

        LayerStyleOverrides.Clear(all);
        LayerStyleOverrides.ClearCatalogMembers(catalog);

        all.IconTint.Should().BeNull();
        all.OffsetX.Should().BeNull();
        catalog.IconTint.Should().BeNull();
        (catalog.OffsetX, catalog.RotationAngle).Should().Be((2d, 30d));
    }

    [Fact]
    public void ChangesCatalogMembers_ATintIsOne_EvenFalse()
    {
        LayerStyleOverrides.ChangesCatalogMembers(new ProjectStyleOverride { IconTint = true }).Should().BeTrue();
        LayerStyleOverrides.ChangesCatalogMembers(new ProjectStyleOverride { IconTint = false }).Should().BeTrue();
        LayerStyleOverrides.ChangesCatalogMembers(new ProjectStyleOverride { RotationAngle = 10 }).Should().BeFalse();
    }

    [Theory]
    [InlineData(null, null, null, null)]
    [InlineData(true, null, null, true)]
    [InlineData(true, false, null, false)]
    [InlineData(null, true, null, true)]
    [InlineData(null, true, false, false)]
    [InlineData(false, null, true, true)]
    [InlineData(false, true, null, true)]
    public void Styled_TheRulesTint_OverTheTypes_OverTheBaseLayers(bool? baseTint, bool? typeTint, bool? ruleTint, bool? expected)
    {
        var baseLayer = _f.Wood;
        baseLayer.IconTint = baseTint;

        var styled = LayerCatalogPromotion.Styled(baseLayer, _f.Pole,
            new ProjectStyleOverride { IconTint = typeTint }, new ProjectStyleOverride { IconTint = ruleTint });

        styled.IconTint.Should().Be(expected);
    }

    [Fact]
    public void Plan_ATintOnlyRuleChange_ReplacesTheRuleOnANewLayer_Tinted()
    {
        var source = _f.KernelSource();
        var draft = LayerStyleDraft.From(null, null, _f.Pole.Id, source.Rules);
        draft.Rules.Single(r => r.RuleId == _f.SteelRule.Id).Style.IconTint = true;

        var plan = LayerCatalogPromotion.Plan(source, draft);

        var layer = plan.AddLayers.Should().ContainSingle().Subject;
        layer.IconTint.Should().BeTrue();
        layer.Color.Should().Be(_f.Steel.Color, "only the tint changed");
        plan.DeleteRuleIds.Should().Contain(_f.SteelRule.Id);
    }

    [Fact]
    public void Plan_ATypeTintOfFalse_BakesFalseIntoEveryNewLayer_ATypesCatchAllIncluded()
    {
        var source = _f.KernelSource();
        var draft = LayerStyleDraft.From(null, null, _f.Pole.Id, source.Rules);
        draft.LayerStyle.IconTint = false;

        var plan = LayerCatalogPromotion.Plan(source, draft);

        plan.IsEmpty.Should().BeFalse("a tint is a catalog member");
        plan.AddLayers.Should().NotBeEmpty().And.OnlyContain(l => l.IconTint == false);
        plan.AddRules.Should().HaveCount(plan.AddLayers.Count);
    }

    [Fact]
    public void Plan_NoTint_NoOtherChange_IsEmpty()
    {
        var source = _f.KernelSource();
        var draft = LayerStyleDraft.From(null, null, _f.Pole.Id, source.Rules);

        LayerCatalogPromotion.Plan(source, draft).IsEmpty.Should().BeTrue();
    }
}
