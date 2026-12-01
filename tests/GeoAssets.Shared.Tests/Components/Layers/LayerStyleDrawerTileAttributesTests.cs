using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Services;
using GeoAssets.Shared.Components.Layers;
using GeoAssets.Shared.Interfaces;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.LayerLegend;
using GeoAssets.Shared.Services.LayerStyle;
using GeoAssets.Shared.Tests.Services;
using GeoAssets.Shared.Tests.Services.LayerLegend;
using GeoAssets.Shared.Tests.Services.LayerStyle;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Layers;

/// <summary>
/// XD01-512 — the style drawer's attribute pickers on a MapLibre map: under the label text and rotation fields, the
/// classification field and each style's rotation field, a hint (<see cref="TileAttributeHint"/>, the input's
/// <c>aria-describedby</c>) says whether the attribute is in the tiles (<c>.is-in</c>), will be added (<c>.is-added</c>) or is over
/// the limit (<c>.is-over</c>), and the suggestions are labelled the same way (<see cref="TileAttributeOptions"/>); outside
/// MapLibre there is no hint and no label.
/// </summary>
public sealed class LayerStyleDrawerTileAttributesTests : BunitContext
{
    private const string Coelba = StyleFixtures.Coelba;

    private readonly StyleFixtures _f = new();
    private readonly ProviderPool _pool = new();
    private readonly FakeLegendProjectSession _session = new();
    private readonly AssetType _siloPole = new() { Id = Guid.NewGuid(), Name = "Silo pole", AllowedGeometryType = GeometryType.Point };

    private sealed class ArgsLocalizer : IJsonStringLocalizer
    {
        public string this[string key] => key;
        public string GetString(string key, params object[] args) => args.Length == 0 ? key : $"{key}:{string.Join('|', args)}";
        public event EventHandler LocalizationChanged { add { } remove { } }
    }

    private sealed class MapContext : ICurrentMapContext
    {
        public string MapDivId => "map";
    }

    private sealed class NoCatalogWriter : ILayerCatalogWriter
    {
        public Task WriteAsync(LayerStyleSource source, LayerCatalogPromotionPlan plan, CancellationToken ct) => Task.CompletedTask;
    }

    public LayerStyleDrawerTileAttributesTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _pool.Add("Kernel REST", LegendRemoteProviderProxy.Create(_f.Catalog(), null, [_f.Pole, _f.Cable]), "rest");
        _pool.Add("COELBA", LegendRemoteProviderProxy.Create(new TestAssetProvider(), Coelba, [_siloPole]), "rest");
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsLocalizer());
        Services.AddSingleton<IProviderPool>(_pool);
        Services.AddSingleton<IProjectSessionService>(_session);
        Services.AddSingleton<LayerScopeWorkspace>();
        Services.AddSingleton<ILayerCatalogWriter>(new NoCatalogWriter());
        Services.AddSingleton<IAttributeClassificationClient>(new FakeClassificationClient());
        Services.AddSingleton(new MapLayerDisplayService(new RecordingMapInterop(), NullLogger<MapLayerDisplayService>.Instance));
        Services.AddSingleton<ICurrentMapContext>(new MapContext());
        Services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
    }

    private void UseRenderMode(MapRenderMode mode) =>
        Services.AddSingleton(Options.Create(new MapInteropOptions { RenderMode = mode }));

    private void OpenScope(ProjectLayerScope scope) =>
        _session.Open(new Project { Id = Guid.NewGuid(), Kind = ProjectKind.General, Name = "General", LayerScope = scope });

    private IRenderedComponent<LayerStyleDrawer> Render(LayerStyleDrawerTab tab, LayerLegendItemKey? key = null) =>
        Render<LayerStyleDrawer>(p => p
            .Add(d => d.Key, key ?? new LayerLegendItemKey(null, _f.Pole.Id))
            .Add(d => d.InitialTab, tab));

    private static string Badge(IRenderedComponent<LayerStyleDrawer> drawer, string hintId)
    {
        var hint = drawer.Find($"#{hintId}");
        hint.ClassList.Should().Contain("tile-attribute-hint");
        hint.GetAttribute("aria-live").Should().Be("polite");
        var badge = hint.QuerySelector(".tile-attribute-badge")!;
        return badge.ClassList.Single(c => c.StartsWith("is-", StringComparison.Ordinal));
    }

    private static IElement RotationFieldButton(IRenderedComponent<LayerStyleDrawer> drawer, int index = 0) =>
        drawer.FindAll("button[role='radio']").Where(b => string.Equals(b.TextContent.Trim(), "layerStyle.rotation.field", StringComparison.Ordinal)).ElementAt(index);

    private static ProjectLayerScope EightKernelLabels() => new()
    {
        Labels = [.. Enumerable.Range(1, 8).Select(i => new ProjectLabelConfig { Enabled = true, AssetTypeId = Guid.NewGuid(), TextField = $"a{i}" })],
    };

    // ── Label tab ────────────────────────────────────────────────────────────

    [Fact]
    public void MapLibre_TheLabelTextField_SaysWhetherItsAttributeIsInTheTiles()
    {
        UseRenderMode(MapRenderMode.MapLibre);
        var drawer = Render(LayerStyleDrawerTab.ScaleAndLabels);
        drawer.Find("#label-enabled").Change(true);

        drawer.Find("#label-field").GetAttribute("aria-describedby").Should().BeNull("no hint renders before an attribute is entered");
        drawer.FindAll("#label-field-tiles").Should().BeEmpty("no attribute is entered yet");

        drawer.Find("#label-field").Change("material");
        drawer.Find("#label-field").GetAttribute("aria-describedby").Should().Be("label-field-tiles");
        Badge(drawer, "label-field-tiles").Should().Be("is-in");
        drawer.Find("#label-field-tiles").TextContent.Should().Contain("layerStyle.tiles.inTiles").And.Contain("layerStyle.tiles.inTilesHelp");

        drawer.Find("#label-field").Change("NU_ALTURA");
        Badge(drawer, "label-field-tiles").Should().Be("is-added");
        drawer.Find("#label-field-tiles").TextContent.Should().Contain("layerStyle.tiles.added").And.Contain("layerStyle.tiles.addedHelp");

        drawer.Find("#label-field").Change("name");
        Badge(drawer, "label-field-tiles").Should().Be("is-in");
    }

    [Fact]
    public void MapLibre_PastTheCap_TheLabelIsOverlayOnly_AndSaysTheCap()
    {
        UseRenderMode(MapRenderMode.MapLibre);
        OpenScope(EightKernelLabels());
        var drawer = Render(LayerStyleDrawerTab.ScaleAndLabels);
        drawer.Find("#label-enabled").Change(true);

        drawer.Find("#label-field").Change("zz_after");

        Badge(drawer, "label-field-tiles").Should().Be("is-over");
        drawer.Find("#label-field-tiles").TextContent.Should().Contain("layerStyle.tiles.overLimit").And.Contain("layerStyle.tiles.overLimitHelp:8");

        drawer.Find("#label-field").Change("a0_before");
        Badge(drawer, "label-field-tiles").Should().Be("is-added", "it sorts first, so the eighth of the others goes overlay-only instead");
    }

    [Fact]
    public void MapLibre_TheLabelRotationField_HasItsOwnHint()
    {
        UseRenderMode(MapRenderMode.MapLibre);
        var drawer = Render(LayerStyleDrawerTab.ScaleAndLabels);
        drawer.Find("#label-enabled").Change(true);

        drawer.Find("#label-rfield").GetAttribute("aria-describedby").Should().BeNull();
        drawer.Find("#label-rfield").Change("ANGULO");
        drawer.Find("#label-rfield").GetAttribute("aria-describedby").Should().Be("label-rfield-tiles");

        Badge(drawer, "label-rfield-tiles").Should().Be("is-added");
    }

    [Fact]
    public void MapLibre_TheLabelSuggestions_AreLabelled()
    {
        UseRenderMode(MapRenderMode.MapLibre);
        var drawer = Render(LayerStyleDrawerTab.ScaleAndLabels);

        drawer.Find("#label-field-keys option[value='material']").GetAttribute("label").Should().Be("layerStyle.tiles.inTiles");
    }

    // ── Classification tab ───────────────────────────────────────────────────

    [Fact]
    public void MapLibre_TheClassificationField_SaysWhetherItsAttributeIsInTheTiles()
    {
        UseRenderMode(MapRenderMode.MapLibre);
        var drawer = Render(LayerStyleDrawerTab.Classification);

        drawer.Find("#classify-field").GetAttribute("aria-describedby").Should().Be("classify-field-help");
        drawer.Find("#classify-field-keys option[value='material']").GetAttribute("label").Should().Be("layerStyle.tiles.inTiles");

        drawer.Find("#classify-field").Change("NU_ALTURA");
        drawer.Find("#classify-field").GetAttribute("aria-describedby").Should().Be("classify-field-help classify-field-tiles");
        Badge(drawer, "classify-field-tiles").Should().Be("is-added");

        drawer.Find("#classify-field").Change("material");
        Badge(drawer, "classify-field-tiles").Should().Be("is-in");
    }

    [Fact]
    public void MapLibre_TheClassificationField_PastTheCap_IsOverlayOnly()
    {
        UseRenderMode(MapRenderMode.MapLibre);
        OpenScope(EightKernelLabels());
        var drawer = Render(LayerStyleDrawerTab.Classification);

        drawer.Find("#classify-field").Change("zz_after");

        Badge(drawer, "classify-field-tiles").Should().Be("is-over");
    }

    // ── Symbology tab ────────────────────────────────────────────────────────

    [Fact]
    public void MapLibre_TheTypesRotationField_HasItsHint_UnderItsIdPrefix()
    {
        UseRenderMode(MapRenderMode.MapLibre);
        var drawer = Render(LayerStyleDrawerTab.Symbology);

        RotationFieldButton(drawer).Click();
        drawer.Find("#style-type-rfield").GetAttribute("aria-describedby").Should().BeNull();
        drawer.Find("#style-type-rfield").Change("ANGULO");
        drawer.Find("#style-type-rfield").GetAttribute("aria-describedby").Should().Be("style-type-rfield-tiles");

        Badge(drawer, "style-type-rfield-tiles").Should().Be("is-added");
        drawer.Find("#style-type-keys option[value='material']").GetAttribute("label").Should().Be("layerStyle.tiles.inTiles");
    }

    [Fact]
    public void MapLibre_ARulesRotationField_HasItsHint_UnderTheRulesIdPrefix()
    {
        UseRenderMode(MapRenderMode.MapLibre);
        var drawer = Render(LayerStyleDrawerTab.Symbology, new LayerLegendItemKey(null, _f.Pole.Id, RuleId: _f.SteelRule.Id));
        var prefix = $"style-rule-{_f.SteelRule.Id:N}";

        RotationFieldButton(drawer, index: 1).Click();
        drawer.Find($"#{prefix}-rfield").GetAttribute("aria-describedby").Should().BeNull();
        drawer.Find($"#{prefix}-rfield").Change("material");
        drawer.Find($"#{prefix}-rfield").GetAttribute("aria-describedby").Should().Be($"{prefix}-rfield-tiles");

        Badge(drawer, $"{prefix}-rfield-tiles").Should().Be("is-in");
    }

    [Fact]
    public void MapLibre_AnInvalidAttributeName_SaysSo_NotThatTheLimitIsReached()
    {
        UseRenderMode(MapRenderMode.MapLibre);
        var drawer = Render(LayerStyleDrawerTab.ScaleAndLabels);
        drawer.Find("#label-enabled").Change(true);

        drawer.Find("#label-field").Change("NU ALTURA");

        Badge(drawer, "label-field-tiles").Should().Be("is-over");
        var hint = drawer.Find("#label-field-tiles").TextContent;
        hint.Should().Contain("layerStyle.tiles.invalid").And.Contain("layerStyle.tiles.invalidHelp");
        hint.Should().NotContain("layerStyle.tiles.overLimit");
    }

    // ── Silo ─────────────────────────────────────────────────────────────────

    [Fact]
    public void MapLibre_ASilosType_IsMarkedToo()
    {
        UseRenderMode(MapRenderMode.MapLibre);
        var drawer = Render(LayerStyleDrawerTab.Classification, new LayerLegendItemKey(Coelba, _siloPole.Id));

        drawer.Find("#classify-field").Change("NU_ALTURA");

        Badge(drawer, "classify-field-tiles").Should().Be("is-added");
    }

    [Fact]
    public void MapLibre_ASilosCap_IsNotTheKernels()
    {
        UseRenderMode(MapRenderMode.MapLibre);
        OpenScope(EightKernelLabels());
        var drawer = Render(LayerStyleDrawerTab.Classification, new LayerLegendItemKey(Coelba, _siloPole.Id));

        drawer.Find("#classify-field").Change("zz_after");

        Badge(drawer, "classify-field-tiles").Should().Be("is-added", "the kernel's eight labels are another tile set's");
    }

    // ── Outside MapLibre ─────────────────────────────────────────────────────

    [Theory]
    [InlineData(MapRenderMode.Leaflet, true)]
    [InlineData(MapRenderMode.Canvas, true)]
    [InlineData(MapRenderMode.WebGL, true)]
    [InlineData(MapRenderMode.Leaflet, false)]
    public void OutsideMapLibre_NoPickerIsMarked(MapRenderMode mode, bool registered)
    {
        if (registered) UseRenderMode(mode);

        var scale = Render(LayerStyleDrawerTab.ScaleAndLabels);
        scale.Find("#label-enabled").Change(true);
        scale.Find("#label-field").Change("NU_ALTURA");
        scale.Find("#label-rfield").Change("ANGULO");
        scale.FindAll(".tile-attribute-hint").Should().BeEmpty();
        scale.Find("#label-field-keys option[value='material']").HasAttribute("label").Should().BeFalse();

        var classify = Render(LayerStyleDrawerTab.Classification);
        classify.Find("#classify-field").Change("NU_ALTURA");
        classify.FindAll(".tile-attribute-hint").Should().BeEmpty();

        var symbology = Render(LayerStyleDrawerTab.Symbology);
        RotationFieldButton(symbology).Click();
        symbology.Find("#style-type-rfield").Change("ANGULO");
        symbology.FindAll(".tile-attribute-hint").Should().BeEmpty();
    }
}
