using Bunit;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;
using GeoAssets.Shared.Components.Layers;
using GeoAssets.Shared.Interfaces;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Tests.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Layers;

/// <summary>
/// XD01-509 — the catalog forms' marker controls: <see cref="AssetTypeManager"/>'s new-type form (picker <c>new-type</c>, an
/// icon URL <c>#new-type-icon</c> with its preview only for the icon shape, none for a line or area type) saves the type's
/// shape and icon; <see cref="LayerStyleEditor"/>'s new-layer form (picker <c>new-layer</c>) saves a point layer's shape and
/// none for a line layer.
/// </summary>
public sealed class CatalogMarkerFormsTests : BunitContext
{
    private readonly TestAssetProvider _repo = new();

    private sealed class KeyLocalizer : IJsonStringLocalizer
    {
        public string this[string key] => key;
        public string GetString(string key, params object[] args) => args.Length == 0 ? key : $"{key}:{string.Join('|', args)}";
        public event EventHandler LocalizationChanged { add { } remove { } }
    }

    private sealed class MapContext : ICurrentMapContext
    {
        public string MapDivId => "map";
    }

    public CatalogMarkerFormsTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<IJsonStringLocalizer>(new KeyLocalizer());
        Services.AddSingleton<IAssetProvider>(_repo);
        Services.AddSingleton(new MapLayerDisplayService(new RecordingMapInterop(), NullLogger<MapLayerDisplayService>.Instance));
        Services.AddSingleton<ICurrentMapContext>(new MapContext());
        ComponentFactories.AddStub<LayerLegendPanel>();
        ComponentFactories.AddStub<ReferenceLayerToggles>();
        ComponentFactories.AddStub<LayerRuleEditor>();
        ComponentFactories.AddStub<LayerStyleDrawer>();
    }

    // ── AssetTypeManager: new type ──────────────────────────────────────────────────────────────────────────

    private IRenderedComponent<AssetTypeManager> OpenNewTypeForm(string name)
    {
        var manager = Render<AssetTypeManager>();
        manager.FindAll("button.geo-tab")[1].Click();
        manager.Find("button.btn-outline.btn-sm").Click();
        manager.Find("input[placeholder='map.layers.typePlaceholder']").Change(name);
        return manager;
    }

    private static void Save(IRenderedComponent<AssetTypeManager> manager) =>
        manager.FindAll(".form-actions button.btn-primary").Single().Click();

    private AssetType Saved(string name) => _repo.GetAssetTypes().Single(t => string.Equals(t.Name, name, StringComparison.Ordinal));

    [Fact]
    public void NewType_ShowsThePicker_CircleChecked_NoIconField()
    {
        var manager = OpenNewTypeForm("Poste");

        manager.Find("#new-type-shape [aria-checked='true']").Id.Should().Be("new-type-shape-circle");
        manager.FindAll("#new-type-icon").Should().BeEmpty();
        manager.FindAll("#new-type-shape-inherit").Should().BeEmpty();
    }

    [Fact]
    public void NewType_WithoutAPickedShape_SavesNone()
    {
        var manager = OpenNewTypeForm("Plain");

        Save(manager);

        var saved = Saved("Plain");
        saved.MarkerShape.Should().BeNull("a circle is the default, never stored");
        saved.IconUrl.Should().BeEmpty();
    }

    [Fact]
    public void NewType_APickedShape_IsSaved()
    {
        var manager = OpenNewTypeForm("Poste");

        manager.Find("#new-type-shape-triangle").Click();
        Save(manager);

        Saved("Poste").MarkerShape.Should().Be(MarkerShape.Triangle);
    }

    [Fact]
    public void NewType_TheIconShape_ShowsTheUrlAndItsPreview_AndSavesBoth_Trimmed()
    {
        var manager = OpenNewTypeForm("Poste");

        manager.Find("#new-type-shape-icon").Click();
        manager.Find("#new-type-icon").Change("  /icons/poste.svg ");

        manager.Find("label[for='new-type-icon']").TextContent.Should().Be("layerStyle.iconUrl");
        manager.Find("#new-type-icon-preview img").GetAttribute("src").Should().Be("http://localhost/icons/poste.svg");
        Save(manager);

        var saved = Saved("Poste");
        saved.MarkerShape.Should().Be(MarkerShape.Icon);
        saved.IconUrl.Should().Be("/icons/poste.svg");
    }

    [Fact]
    public void NewType_AnIconFromAnotherOrigin_IsRefusedInThePreview()
    {
        var manager = OpenNewTypeForm("Poste");

        manager.Find("#new-type-shape-icon").Click();
        manager.Find("#new-type-icon").Change("https://evil.example.test/poste.svg");

        manager.FindAll("#new-type-icon-preview img").Should().BeEmpty();
        manager.Find("#new-type-icon-preview .marker-icon-refused").GetAttribute("role").Should().Be("alert");
    }

    [Fact]
    public void NewType_AnIconUrlTyped_ThenAnotherShapePicked_IsNotSaved()
    {
        var manager = OpenNewTypeForm("Poste");

        manager.Find("#new-type-shape-icon").Click();
        manager.Find("#new-type-icon").Change("/icons/poste.svg");
        manager.Find("#new-type-shape-star").Click();
        Save(manager);

        var saved = Saved("Poste");
        saved.MarkerShape.Should().Be(MarkerShape.Star);
        saved.IconUrl.Should().BeEmpty();
    }

    [Theory]
    [InlineData("LineString")]
    [InlineData("Polygon")]
    public void NewType_ALineOrAreaType_HasNoPicker_AndSavesNoShape(string geometry)
    {
        var manager = OpenNewTypeForm("Cable");
        manager.Find("#new-type-shape-star").Click();

        manager.Find("select").Change(geometry);

        manager.FindAll("#new-type-shape").Should().BeEmpty();
        Save(manager);
        Saved("Cable").MarkerShape.Should().BeNull();
    }

    [Fact]
    public void NewType_TheFormIsReset_AfterSaving()
    {
        var manager = OpenNewTypeForm("Poste");
        manager.Find("#new-type-shape-icon").Click();
        manager.Find("#new-type-icon").Change("/icons/poste.svg");
        Save(manager);

        manager.Find("button.btn-outline.btn-sm").Click();

        manager.Find("#new-type-shape [aria-checked='true']").Id.Should().Be("new-type-shape-circle");
        manager.FindAll("#new-type-icon").Should().BeEmpty();
    }

    // ── LayerStyleEditor: new layer ─────────────────────────────────────────────────────────────────────────

    private IRenderedComponent<LayerStyleEditor> OpenNewLayerForm(string name)
    {
        var editor = Render<LayerStyleEditor>();
        editor.Find(".section-header-row button.btn-icon").Click();
        editor.Find("input[placeholder='map.layers.styles.namePlaceholder']").Change(name);
        return editor;
    }

    private Layer SavedLayer(string name) => _repo.GetLayers().Single(l => string.Equals(l.Name, name, StringComparison.Ordinal));

    [Fact]
    public void NewLayer_APointLayer_SavesThePickedShape()
    {
        var editor = OpenNewLayerForm("Over capacity");

        editor.Find("#new-layer-shape [aria-checked='true']").Id.Should().Be("new-layer-shape-circle");
        editor.Find("#new-layer-shape-star").Click();
        editor.Find("button.btn-primary.btn-sm").Click();

        SavedLayer("Over capacity").MarkerShape.Should().Be(MarkerShape.Star);
    }

    [Fact]
    public void NewLayer_WithoutAPickedShape_SavesNone_SoItInheritsTheTypes()
    {
        var editor = OpenNewLayerForm("Plain");

        editor.Find("button.btn-primary.btn-sm").Click();

        SavedLayer("Plain").MarkerShape.Should().BeNull();
    }

    [Fact]
    public void NewLayer_TheIconShape_PreviewsTheIconField()
    {
        var editor = OpenNewLayerForm("Icons");
        editor.FindAll("#new-layer-icon-preview").Should().BeEmpty();

        editor.Find("#new-layer-shape-icon").Click();
        editor.Find("input[placeholder='map.layers.styles.icon']").Change("/icons/pole.png");

        editor.Find("#new-layer-icon-preview img").GetAttribute("src").Should().Be("http://localhost/icons/pole.png");
        editor.Find("button.btn-primary.btn-sm").Click();
        var saved = SavedLayer("Icons");
        (saved.MarkerShape, saved.IconUrl).Should().Be((MarkerShape.Icon, "/icons/pole.png"));
    }

    [Fact]
    public void NewLayer_ALineLayer_HasNoPicker_AndSavesNoShape()
    {
        var editor = OpenNewLayerForm("Cable");
        editor.Find("#new-layer-shape-star").Click();

        editor.Find("select").Change("LineString");

        editor.FindAll("#new-layer-shape").Should().BeEmpty();
        editor.Find("button.btn-primary.btn-sm").Click();
        SavedLayer("Cable").MarkerShape.Should().BeNull();
    }
}
