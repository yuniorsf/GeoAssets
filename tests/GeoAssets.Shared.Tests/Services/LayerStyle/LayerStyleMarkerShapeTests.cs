using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerStyle;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerStyle;

/// <summary>
/// XD01-509 — the style drawer's overrides carry the point marker's shape: <see cref="LayerStyleOverrides"/> copies it,
/// keeps a shape-only override, clears it with the catalog members and counts it as one; and a promotion to the catalog
/// (<see cref="LayerCatalogPromotion"/>) bakes it into the new layer — the rule's over the type's over the base layer's.
/// </summary>
public sealed class LayerStyleMarkerShapeTests
{
    private readonly StyleFixtures _f = new();

    [Fact]
    public void Copy_CarriesTheShape()
    {
        var copy = LayerStyleOverrides.Copy(new ProjectStyleOverride { MarkerShape = MarkerShape.Star, IconUrl = "a.png" });

        copy.MarkerShape.Should().Be(MarkerShape.Star);
        copy.IconUrl.Should().Be("a.png");
    }

    [Fact]
    public void Normalize_AShapeOnlyOverride_IsKept()
    {
        var normalized = LayerStyleOverrides.Normalize(new ProjectStyleOverride { MarkerShape = MarkerShape.Triangle, Color = "  " });

        normalized.Should().NotBeNull();
        normalized!.MarkerShape.Should().Be(MarkerShape.Triangle);
        normalized.Color.Should().BeNull();
    }

    [Fact]
    public void Clear_AndClearCatalogMembers_DropTheShape_ButKeepOffsetAndRotation()
    {
        var all = new ProjectStyleOverride { MarkerShape = MarkerShape.Star, OffsetX = 2 };
        var catalog = new ProjectStyleOverride { MarkerShape = MarkerShape.Star, OffsetX = 2, RotationAngle = 30 };

        LayerStyleOverrides.Clear(all);
        LayerStyleOverrides.ClearCatalogMembers(catalog);

        all.MarkerShape.Should().BeNull();
        all.OffsetX.Should().BeNull();
        catalog.MarkerShape.Should().BeNull();
        (catalog.OffsetX, catalog.RotationAngle).Should().Be((2d, 30d));
    }

    [Fact]
    public void ChangesCatalogMembers_AShapeIsOne()
    {
        LayerStyleOverrides.ChangesCatalogMembers(new ProjectStyleOverride { MarkerShape = MarkerShape.Circle }).Should().BeTrue();
        LayerStyleOverrides.ChangesCatalogMembers(new ProjectStyleOverride { OffsetX = 3 }).Should().BeFalse();
    }

    [Fact]
    public void Styled_TheRulesShape_OverTheTypes_OverTheBaseLayers()
    {
        var baseLayer = _f.Wood;
        baseLayer.MarkerShape = MarkerShape.Square;

        LayerCatalogPromotion.Styled(baseLayer, _f.Pole, new ProjectStyleOverride { MarkerShape = MarkerShape.Triangle }, new ProjectStyleOverride { MarkerShape = MarkerShape.Star })
            .MarkerShape.Should().Be(MarkerShape.Star);
        LayerCatalogPromotion.Styled(baseLayer, _f.Pole, new ProjectStyleOverride { MarkerShape = MarkerShape.Triangle }, new ProjectStyleOverride { Color = "#000000" })
            .MarkerShape.Should().Be(MarkerShape.Triangle);
        LayerCatalogPromotion.Styled(baseLayer, _f.Pole, null, null).MarkerShape.Should().Be(MarkerShape.Square);
    }

    [Fact]
    public void Plan_AShapeOnlyRuleChange_ReplacesTheRuleOnANewLayer_OfThatShape()
    {
        var source = _f.KernelSource();
        var draft = LayerStyleDraft.From(null, null, _f.Pole.Id, source.Rules);
        draft.Rules.Single(r => r.RuleId == _f.SteelRule.Id).Style.MarkerShape = MarkerShape.Star;

        var plan = LayerCatalogPromotion.Plan(source, draft);

        var layer = plan.AddLayers.Should().ContainSingle().Subject;
        layer.MarkerShape.Should().Be(MarkerShape.Star);
        layer.Color.Should().Be(_f.Steel.Color, "only the shape changed");
        plan.DeleteRuleIds.Should().Contain(_f.SteelRule.Id);
    }

    [Fact]
    public void Plan_AShapeOnlyTypeChange_BakesTheShapeIntoTheNewLayers()
    {
        var source = _f.KernelSource();
        var draft = LayerStyleDraft.From(null, null, _f.Pole.Id, source.Rules);
        draft.LayerStyle.MarkerShape = MarkerShape.Triangle;

        var plan = LayerCatalogPromotion.Plan(source, draft);

        plan.IsEmpty.Should().BeFalse("a shape is a catalog member");
        plan.AddLayers.Should().NotBeEmpty().And.OnlyContain(l => l.MarkerShape == MarkerShape.Triangle);
    }
}
