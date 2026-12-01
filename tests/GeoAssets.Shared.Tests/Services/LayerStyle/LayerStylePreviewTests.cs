using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Services.LayerLegend;
using GeoAssets.Shared.Services.LayerStyle;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerStyle;

/// <summary>
/// XD01-506 — <see cref="LayerStylePreview"/>: the drawer's swatches resolved as the legend resolves them — the type's own
/// style, the draft's type override over it, a rule's layer under the type override and its own override on top, one swatch
/// per class — and the geometry its controls are for.
/// </summary>
public sealed class LayerStylePreviewTests
{
    private readonly StyleFixtures _f = new();

    [Fact]
    public void TypeBase_IsTheLegendsAssetTypeSwatch()
    {
        var source = _f.KernelSource();

        LayerStylePreview.TypeBase(source).Should().Be(LayerLegendSwatches.ForAssetType(_f.Pole, source.Layers));
    }

    [Fact]
    public void TypeSwatch_LaysTheDraftsTypeOverrideOverIt()
    {
        var source = _f.KernelSource();
        var draft = _f.Draft();
        draft.LayerStyle.Color = "#010101";
        draft.LayerStyle.FillColor = "   ";

        var swatch = LayerStylePreview.TypeSwatch(source, draft);

        swatch.Color.Should().Be("#010101");
        swatch.FillColor.Should().Be(LayerStylePreview.TypeBase(source).FillColor, "a blank color inherits");
    }

    [Fact]
    public void RuleSwatch_ItsLayer_UnderTheTypeOverride_UnderItsOwn()
    {
        var source = _f.KernelSource();
        var draft = _f.Draft();
        draft.LayerStyle.Weight = 8;
        draft.LayerStyle.Color = "#020202";
        var steel = draft.Rules.Single(r => r.RuleId == _f.SteelRule.Id);
        steel.Style.Color = "#030303";

        var ruleBase = LayerStylePreview.RuleBase(source, draft, steel);
        var swatch = LayerStylePreview.RuleSwatch(source, draft, steel);

        ruleBase.Radius.Should().Be(_f.Steel.Radius);
        ruleBase.Weight.Should().Be(8);
        ruleBase.Color.Should().Be("#020202");
        ruleBase.Geometry.Should().Be(GeometryType.Point);
        swatch.Color.Should().Be("#030303");
        swatch.Weight.Should().Be(8);
    }

    [Fact]
    public void ClassSwatches_OnePerClass_NoneWithoutAClassification()
    {
        var source = _f.KernelSource();
        var draft = _f.Draft();
        LayerStylePreview.ClassSwatches(source, draft).Should().BeEmpty();

        draft.Classification = new ProjectClassificationScheme
        {
            Classes = [new() { Value = "a", Color = "#aa0000" }, new() { Value = "b", Color = "#00bb00" }],
        };

        LayerStylePreview.ClassSwatches(source, draft).Select(s => s.Color).Should().Equal("#aa0000", "#00bb00");
    }

    [Fact]
    public void GeometryOf_TheAllowedGeometry_ElseTheDefaultLayers_ElseAny()
    {
        var source = _f.KernelSource();
        LayerStylePreview.GeometryOf(source).Should().Be(GeometryType.Point);

        var line = new Layer { Id = Guid.NewGuid(), GeometryType = GeometryType.LineString };
        var unconstrained = new AssetType { Id = Guid.NewGuid(), DefaultLayerId = line.Id };
        LayerStylePreview.GeometryOf(source with { AssetType = unconstrained, Layers = [line] }).Should().Be(GeometryType.LineString);
        LayerStylePreview.GeometryOf(source with { AssetType = new AssetType { Id = Guid.NewGuid() } }).Should().BeNull();
        LayerStylePreview.GeometryOf(source with { AssetType = unconstrained, Layers = [] }).Should().BeNull();
    }

    [Fact]
    public void NullArguments_Throw()
    {
        var source = _f.KernelSource();
        var draft = _f.Draft();
        var rule = draft.Rules[0];

        FluentActions.Invoking(() => LayerStylePreview.TypeBase(null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => LayerStylePreview.TypeSwatch(source, null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => LayerStylePreview.RuleBase(source, draft, null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => LayerStylePreview.RuleSwatch(source, draft, null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => LayerStylePreview.ClassSwatches(source, null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => LayerStylePreview.GeometryOf(null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => LayerStylePreview.RuleBase(null!, draft, rule)).Should().Throw<ArgumentNullException>();
    }
}
