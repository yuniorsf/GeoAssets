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
/// XD01-510 — the catalog forms' icon tint switch: <see cref="AssetTypeManager"/>'s new-type form (<c>#new-type-icon-tint</c>)
/// and <see cref="LayerStyleEditor"/>'s new-layer form (<c>#new-layer-icon-tint</c>) show a described <c>role="switch"</c>
/// only for the icon shape, tint the icon's preview in the form's color, and save <c>true</c> only when it is on for an icon
/// (else <c>null</c> = untinted/inherit — never a stored <c>false</c>); each form is reset after saving.
/// </summary>
public sealed class CatalogIconTintFormsTests : BunitContext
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

    public CatalogIconTintFormsTests()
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
    public void NewType_TheSwitch_OnlyForTheIconShape_Described_Off()
    {
        var manager = OpenNewTypeForm("Poste");
        manager.FindAll("#new-type-icon-tint").Should().BeEmpty("a circle has no icon to tint");

        manager.Find("#new-type-shape-icon").Click();

        var input = manager.Find("#new-type-icon-tint");
        input.GetAttribute("role").Should().Be("switch");
        input.GetAttribute("aria-describedby").Should().Be("new-type-icon-tint-help");
        input.HasAttribute("checked").Should().BeFalse();
        manager.Find("label[for='new-type-icon-tint']").TextContent.Should().Be("layerStyle.iconTint");
        manager.Find("#new-type-icon-tint-help").TextContent.Should().Be("layerStyle.iconTintHelp");
    }

    [Fact]
    public void NewType_TheSwitchOn_TintsThePreview_AndSavesTrue()
    {
        var manager = OpenNewTypeForm("Poste");
        manager.Find("#new-type-shape-icon").Click();
        manager.Find("#new-type-icon").Change("/icons/poste.svg");

        manager.Find("#new-type-icon-tint").Change(true);

        manager.FindAll("#new-type-icon-preview img").Should().BeEmpty();
        manager.Find("#new-type-icon-preview .marker-icon-preview-tinted").GetAttribute("role").Should().Be("img");
        manager.Find("#new-type-icon-preview .marker-icon-preview-silhouette").GetAttribute("style")
            .Should().Contain("mask-image:url(\"http://localhost/icons/poste.svg\")");
        Save(manager);

        var saved = Saved("Poste");
        (saved.MarkerShape, saved.IconUrl, saved.IconTint).Should().Be((MarkerShape.Icon, "/icons/poste.svg", (bool?)true));
    }

    [Fact]
    public void NewType_TheSwitchOff_SavesNoTint()
    {
        var manager = OpenNewTypeForm("Plain icon");
        manager.Find("#new-type-shape-icon").Click();
        manager.Find("#new-type-icon").Change("/icons/poste.svg");
        manager.Find("#new-type-icon-tint").Change(true);
        manager.Find("#new-type-icon-tint").Change(false);

        Save(manager);

        Saved("Plain icon").IconTint.Should().BeNull("off is untinted — never a stored false");
    }

    [Fact]
    public void NewType_TheSwitchOn_ThenAnotherShapePicked_SavesNoTint()
    {
        var manager = OpenNewTypeForm("Poste");
        manager.Find("#new-type-shape-icon").Click();
        manager.Find("#new-type-icon").Change("/icons/poste.svg");
        manager.Find("#new-type-icon-tint").Change(true);

        manager.Find("#new-type-shape-star").Click();
        Save(manager);

        var saved = Saved("Poste");
        (saved.MarkerShape, saved.IconTint).Should().Be((MarkerShape.Star, (bool?)null));
    }

    [Fact]
    public void NewType_TheFormIsReset_AfterSaving_SwitchOff()
    {
        var manager = OpenNewTypeForm("Poste");
        manager.Find("#new-type-shape-icon").Click();
        manager.Find("#new-type-icon-tint").Change(true);
        Save(manager);

        manager.Find("button.btn-outline.btn-sm").Click();
        manager.Find("#new-type-shape-icon").Click();

        manager.Find("#new-type-icon-tint").HasAttribute("checked").Should().BeFalse();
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
    public void NewLayer_TheSwitch_OnlyForTheIconShape_Described()
    {
        var editor = OpenNewLayerForm("Icons");
        editor.FindAll("#new-layer-icon-tint").Should().BeEmpty();

        editor.Find("#new-layer-shape-icon").Click();

        var input = editor.Find("#new-layer-icon-tint");
        input.GetAttribute("role").Should().Be("switch");
        input.GetAttribute("aria-describedby").Should().Be("new-layer-icon-tint-help");
        editor.Find("#new-layer-icon-tint-help").TextContent.Should().Be("layerStyle.iconTintHelp");
    }

    [Fact]
    public void NewLayer_TheSwitchOn_TintsThePreview_AndSavesTrue()
    {
        var editor = OpenNewLayerForm("Tinted");
        editor.Find("#new-layer-shape-icon").Click();
        editor.Find("input[placeholder='map.layers.styles.icon']").Change("/icons/pole.png");

        editor.Find("#new-layer-icon-tint").Change(true);

        editor.FindAll("#new-layer-icon-preview img").Should().BeEmpty();
        editor.Find("#new-layer-icon-preview .marker-icon-preview-silhouette").GetAttribute("style")
            .Should().StartWith("background-color:#").And.Contain("mask-image:url(\"http://localhost/icons/pole.png\")");
        editor.Find("button.btn-primary.btn-sm").Click();

        var saved = SavedLayer("Tinted");
        (saved.MarkerShape, saved.IconUrl, saved.IconTint).Should().Be((MarkerShape.Icon, "/icons/pole.png", (bool?)true));
    }

    [Fact]
    public void NewLayer_WithoutTheSwitch_SavesNoTint_SoItInheritsTheTypes()
    {
        var editor = OpenNewLayerForm("Plain");
        editor.Find("#new-layer-shape-icon").Click();
        editor.Find("input[placeholder='map.layers.styles.icon']").Change("/icons/pole.png");

        editor.Find("button.btn-primary.btn-sm").Click();

        SavedLayer("Plain").IconTint.Should().BeNull();
    }

    [Fact]
    public void NewLayer_ALineLayer_SavesNoTint()
    {
        var editor = OpenNewLayerForm("Cable");
        editor.Find("#new-layer-shape-icon").Click();
        editor.Find("#new-layer-icon-tint").Change(true);

        editor.Find("select").Change("LineString");

        editor.FindAll("#new-layer-icon-tint").Should().BeEmpty();
        editor.Find("button.btn-primary.btn-sm").Click();
        SavedLayer("Cable").IconTint.Should().BeNull();
    }
}
