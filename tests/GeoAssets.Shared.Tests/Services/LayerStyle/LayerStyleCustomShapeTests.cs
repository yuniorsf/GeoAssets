using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerStyle;
using Xunit;
using static GeoAssets.Shared.Tests.Services.CustomShapeFixtures;

namespace GeoAssets.Shared.Tests.Services.LayerStyle;

/// <summary>
/// XD01-511 — Project shapes in the style drawer: <see cref="LayerStyleOverrides"/> copies the shape id, keeps it only with
/// <see cref="MarkerShape.Custom"/>, clears it with everything, but keeps it through a promotion (the catalog can't name a
/// Project shape) and doesn't count it as a catalog member; <see cref="LayerCatalogPromotion"/> never writes
/// <see cref="MarkerShape.Custom"/> to the catalog; a draft carries the scope's library and knows when it draws a Project
/// shape (<see cref="LayerStyleDraft.UsesProjectShapes"/>); its previews draw the shape from that library.
/// </summary>
public sealed class LayerStyleCustomShapeTests
{
    private readonly StyleFixtures _f = new();

    // ── LayerStyleOverrides ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Copy_KeepsTheShapeId()
    {
        var copy = LayerStyleOverrides.Copy(Custom(RecloserId));

        (copy.MarkerShape, copy.MarkerSymbolId).Should().Be((MarkerShape.Custom, RecloserId));
    }

    [Fact]
    public void Normalize_KeepsTheIdWithCustom_DropsItOtherwise()
    {
        LayerStyleOverrides.Normalize(Custom(RecloserId))!.MarkerSymbolId.Should().Be(RecloserId);
        LayerStyleOverrides.Normalize(new ProjectStyleOverride { MarkerShape = MarkerShape.Star, MarkerSymbolId = RecloserId })!
            .MarkerSymbolId.Should().BeNull();
        LayerStyleOverrides.Normalize(new ProjectStyleOverride { Color = "#000000", MarkerSymbolId = RecloserId })!
            .MarkerSymbolId.Should().BeNull();
        LayerStyleOverrides.Normalize(new ProjectStyleOverride { MarkerSymbolId = RecloserId }).Should().BeNull("an id alone changes nothing");
    }

    [Fact]
    public void Normalize_DoesNotChangeItsInput()
    {
        var style = new ProjectStyleOverride { MarkerShape = MarkerShape.Star, MarkerSymbolId = RecloserId };

        LayerStyleOverrides.Normalize(style);

        style.MarkerSymbolId.Should().Be(RecloserId);
    }

    [Fact]
    public void Clear_DropsTheShapeAndItsId()
    {
        var style = Custom(RecloserId);

        LayerStyleOverrides.Clear(style);

        (style.MarkerShape, style.MarkerSymbolId).Should().Be((null, null));
    }

    [Fact]
    public void ClearCatalogMembers_KeepsAProjectShape_ButDropsABuiltInOne()
    {
        var custom = Custom(RecloserId, "#ff0000");
        var builtIn = new ProjectStyleOverride { MarkerShape = MarkerShape.Star, MarkerSymbolId = RecloserId, Color = "#ff0000" };

        LayerStyleOverrides.ClearCatalogMembers(custom);
        LayerStyleOverrides.ClearCatalogMembers(builtIn);

        custom.Should().BeEquivalentTo(new { MarkerShape = (MarkerShape?)MarkerShape.Custom, MarkerSymbolId = (Guid?)RecloserId, Color = (string?)null });
        builtIn.Should().BeEquivalentTo(new { MarkerShape = (MarkerShape?)null, MarkerSymbolId = (Guid?)null, Color = (string?)null });
    }

    [Fact]
    public void ChangesCatalogMembers_AProjectShapeIsNone()
    {
        LayerStyleOverrides.ChangesCatalogMembers(Custom(RecloserId)).Should().BeFalse();
        LayerStyleOverrides.ChangesCatalogMembers(Custom(RecloserId, "#ff0000")).Should().BeTrue("the color is");
        LayerStyleOverrides.ChangesCatalogMembers(new ProjectStyleOverride { MarkerShape = MarkerShape.Star }).Should().BeTrue();
    }

    [Fact]
    public void UsesProjectShape_OnlyCustom()
    {
        LayerStyleOverrides.UsesProjectShape(Custom(RecloserId)).Should().BeTrue();
        LayerStyleOverrides.UsesProjectShape(new ProjectStyleOverride { MarkerShape = MarkerShape.Custom }).Should().BeTrue();
        LayerStyleOverrides.UsesProjectShape(new ProjectStyleOverride { MarkerShape = MarkerShape.Star, MarkerSymbolId = RecloserId }).Should().BeFalse();
        LayerStyleOverrides.UsesProjectShape(null).Should().BeFalse();
    }

    // ── LayerCatalogPromotion ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Styled_NeverWritesCustom_TheBuiltInUnderneathStays()
    {
        var baseLayer = _f.Wood;
        baseLayer.MarkerShape = MarkerShape.Square;

        LayerCatalogPromotion.Styled(baseLayer, _f.Pole, Custom(RecloserId), Custom(PinId)).MarkerShape.Should().Be(MarkerShape.Square);
        LayerCatalogPromotion.Styled(baseLayer, _f.Pole, new ProjectStyleOverride { MarkerShape = MarkerShape.Triangle }, Custom(PinId))
            .MarkerShape.Should().Be(MarkerShape.Triangle, "a rule's Project shape falls through to the type's built-in");
        LayerCatalogPromotion.Styled(baseLayer, _f.Pole, Custom(RecloserId), new ProjectStyleOverride { MarkerShape = MarkerShape.Star })
            .MarkerShape.Should().Be(MarkerShape.Star);
    }

    [Fact]
    public void Plan_AProjectShapeOnlyDraft_WritesNothing()
    {
        var source = _f.KernelSource();
        var draft = LayerStyleDraft.From(null, null, _f.Pole.Id, source.Rules);
        draft.LayerStyle.MarkerShape = MarkerShape.Custom;
        draft.LayerStyle.MarkerSymbolId = RecloserId;
        draft.Rules[0].Style.MarkerShape = MarkerShape.Custom;
        draft.Rules[0].Style.MarkerSymbolId = PinId;

        var plan = LayerCatalogPromotion.Plan(source, draft);

        plan.IsEmpty.Should().BeTrue("the catalog can't hold a Project shape — it stays the Project's override");
    }

    [Fact]
    public void Plan_AProjectShapeWithAColor_PromotesTheColorOnly_NoCustomInTheCatalog()
    {
        var source = _f.KernelSource();
        var draft = LayerStyleDraft.From(null, null, _f.Pole.Id, source.Rules);
        draft.LayerStyle.MarkerShape = MarkerShape.Custom;
        draft.LayerStyle.MarkerSymbolId = RecloserId;
        draft.LayerStyle.Color = "#df8e1d";

        var plan = LayerCatalogPromotion.Plan(source, draft);

        plan.AddLayers.Should().NotBeEmpty()
            .And.OnlyContain(l => l.Color == "#df8e1d")
            .And.OnlyContain(l => l.MarkerShape != MarkerShape.Custom);
    }

    [Fact]
    public void AfterPromotion_TheProjectShapeStaysTheDraftsOverride()
    {
        var source = _f.KernelSource();
        var draft = LayerStyleDraft.From(null, null, _f.Pole.Id, source.Rules);
        draft.LayerStyle.MarkerShape = MarkerShape.Custom;
        draft.LayerStyle.MarkerSymbolId = RecloserId;
        draft.LayerStyle.Color = "#df8e1d";
        var plan = LayerCatalogPromotion.Plan(source, draft);

        draft.AfterPromotion(plan);

        draft.LayerStyle.Should().BeEquivalentTo(new { MarkerShape = (MarkerShape?)MarkerShape.Custom, MarkerSymbolId = (Guid?)RecloserId, Color = (string?)null });
        draft.UsesProjectShapes.Should().BeTrue();
    }

    // ── LayerStyleDraft / LayerStylePreview ──────────────────────────────────────────────────────────────────

    [Fact]
    public void Draft_CarriesTheScopesLibrary_AndItsShapeIds()
    {
        var scope = new ProjectLayerScope
        {
            Overrides = [new ProjectLayerOverride { LayerId = _f.Pole.Id, Visible = true, Style = Custom(RecloserId) }],
            RuleOverrides = [new ProjectRuleOverride { AssetTypeId = _f.Pole.Id, RuleId = _f.WoodRule.Id, StyleOverride = Custom(PinId) }],
            MarkerSymbols = [Recloser(), Pin()],
        };

        var draft = _f.Draft(scope);

        draft.MarkerSymbols.Select(s => s.Id).Should().Equal(RecloserId, PinId);
        draft.MarkerSymbols[0].Should().NotBeSameAs(scope.MarkerSymbols[0], "the draft is a working copy");
        draft.LayerStyle.MarkerSymbolId.Should().Be(RecloserId);
        draft.Rules.Single(r => r.RuleId == _f.WoodRule.Id).Style.MarkerSymbolId.Should().Be(PinId);
        draft.UsesProjectShapes.Should().BeTrue();
    }

    [Fact]
    public void Draft_WithoutAScopeOrShapes_HasAnEmptyLibrary_AndUsesNone()
    {
        var draft = _f.Draft();

        draft.MarkerSymbols.Should().BeEmpty();
        draft.UsesProjectShapes.Should().BeFalse();
    }

    [Fact]
    public void UsesProjectShapes_ARuleAloneIsEnough()
    {
        var draft = _f.Draft();
        draft.Rules[1].Style.MarkerShape = MarkerShape.Custom;

        draft.UsesProjectShapes.Should().BeTrue();
    }

    [Fact]
    public void MergeInto_KeepsTheScopesOwnLibrary()
    {
        var scope = new ProjectLayerScope { MarkerSymbols = [Recloser(), Pin()] };
        var draft = _f.Draft(scope);
        draft.MarkerSymbols = [];
        draft.LayerStyle.MarkerShape = MarkerShape.Custom;
        draft.LayerStyle.MarkerSymbolId = PinId;

        var merged = draft.MergeInto(scope);

        merged.MarkerSymbols.Select(s => s.Id).Should().Equal(RecloserId, PinId);
        merged.Overrides.Should().ContainSingle().Which.Style.Should().BeEquivalentTo(Custom(PinId));
    }

    [Fact]
    public void Preview_TypeAndRuleSwatches_DrawTheDraftsShapes()
    {
        var source = _f.KernelSource();
        var draft = _f.Draft(new ProjectLayerScope { MarkerSymbols = [Recloser(), Pin()] });
        draft.LayerStyle.MarkerShape = MarkerShape.Custom;
        draft.LayerStyle.MarkerSymbolId = RecloserId;
        var steel = draft.Rules.Single(r => r.RuleId == _f.SteelRule.Id);
        steel.Style.MarkerShape = MarkerShape.Custom;
        steel.Style.MarkerSymbolId = PinId;
        var wood = draft.Rules.Single(r => r.RuleId == _f.WoodRule.Id);

        LayerStylePreview.TypeSwatch(source, draft).MarkerOutline.Should().Be(Recloser().Outline);
        LayerStylePreview.RuleSwatch(source, draft, steel).MarkerOutline.Should().Be(Pin().Outline);
        LayerStylePreview.RuleBase(source, draft, wood).MarkerOutline.Should().Be(Recloser().Outline, "a rule inherits the type's shape");
        LayerStylePreview.RuleSwatch(source, draft, wood).MarkerSymbolId.Should().Be(RecloserId);
    }

    [Fact]
    public void Preview_AShapeNoLongerInTheLibrary_IsACircle()
    {
        var source = _f.KernelSource();
        var draft = _f.Draft(new ProjectLayerScope { MarkerSymbols = [Pin()] });
        draft.LayerStyle.MarkerShape = MarkerShape.Custom;
        draft.LayerStyle.MarkerSymbolId = RecloserId;

        LayerStylePreview.TypeSwatch(source, draft).Marker.Should().Be(MarkerShape.Circle);
    }
}
