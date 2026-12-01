using Bunit;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;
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
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Layers;

/// <summary>
/// XD01-509 — the style drawer's marker controls (<see cref="LayerStyleFields"/>): a point type shows the shape picker with
/// the inherited shape checked; picking a shape previews it (<see cref="LayerScopeWorkspace.SetPreview"/>) for the type or
/// for one rule, ↺ drops it, Apply writes it; an icon shows its preview under the map's origin rule; a line type has none.
/// </summary>
public sealed class LayerStyleDrawerMarkerTests : BunitContext
{
    private readonly StyleFixtures _f = new();
    private readonly ProviderPool _pool = new();
    private readonly FakeLegendProjectSession _session = new();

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

    public LayerStyleDrawerMarkerTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _pool.Add("Kernel REST", LegendRemoteProviderProxy.Create(_f.Catalog(), null, [_f.Pole, _f.Cable]), "rest");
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

    private LayerScopeWorkspace Workspace => Services.GetRequiredService<LayerScopeWorkspace>();

    private IRenderedComponent<LayerStyleDrawer> RenderDrawer(Guid assetTypeId, Guid? ruleId = null) =>
        Render<LayerStyleDrawer>(p => p
            .Add(d => d.Key, new LayerLegendItemKey(null, assetTypeId, ruleId))
            .Add(d => d.InitialTab, LayerStyleDrawerTab.Symbology)
            .Add(d => d.OnClosed, () => { }));

    private ProjectStyleOverride? PoleStyle(ProjectLayerScope? scope) =>
        scope?.Overrides.SingleOrDefault(o => o.LayerId == _f.Pole.Id && o.TenantDomain is null)?.Style;

    private static string? Checked(IRenderedComponent<LayerStyleDrawer> drawer, string prefix) =>
        drawer.FindAll($"#{prefix}-shape [role='radio'][aria-checked='true']").SingleOrDefault()?.Id;

    [Fact]
    public void APointType_ShowsThePicker_WithTheInheritedCircleChecked_AndNoInherit()
    {
        var drawer = RenderDrawer(_f.Pole.Id);

        drawer.Find("#style-type-shape").GetAttribute("role").Should().Be("radiogroup");
        Checked(drawer, "style-type").Should().Be("style-type-shape-circle");
        drawer.FindAll("#style-type-shape-inherit").Should().BeEmpty();
    }

    [Fact]
    public void ATypeWithItsOwnShape_ShowsItChecked_AsInherited()
    {
        _f.Pole.MarkerShape = MarkerShape.Triangle;

        var drawer = RenderDrawer(_f.Pole.Id);

        Checked(drawer, "style-type").Should().Be("style-type-shape-triangle");
    }

    [Fact]
    public void ALineType_HasNoPicker()
    {
        var drawer = RenderDrawer(_f.Cable.Id);

        drawer.FindAll("#style-type-shape").Should().BeEmpty();
    }

    [Fact]
    public void PickingAShape_PreviewsIt_WithoutMarkingAnythingDirty()
    {
        _session.Open(new Project { Id = Guid.NewGuid(), Kind = ProjectKind.General, Name = "General" });
        var drawer = RenderDrawer(_f.Pole.Id);

        drawer.Find("#style-type-shape-triangle").Click();

        PoleStyle(Workspace.Preview)!.MarkerShape.Should().Be(MarkerShape.Triangle);
        Checked(drawer, "style-type").Should().Be("style-type-shape-triangle");
        _session.IsDirty.Should().BeFalse();
        _session.LayerScopeWrites.Should().BeEmpty();
    }

    [Fact]
    public void TheInheritButton_DropsTheShape_FromThePreview()
    {
        var drawer = RenderDrawer(_f.Pole.Id);
        drawer.Find("#style-type-shape-star").Click();

        drawer.Find("#style-type-shape-inherit").Click();

        PoleStyle(Workspace.Preview)?.MarkerShape.Should().BeNull();
        Checked(drawer, "style-type").Should().Be("style-type-shape-circle");
    }

    [Fact]
    public void Apply_WritesThePickedShape()
    {
        _session.Open(new Project { Id = Guid.NewGuid(), Kind = ProjectKind.General, Name = "General" });
        var drawer = RenderDrawer(_f.Pole.Id);
        drawer.Find("#style-type-shape-diamond").Click();

        drawer.FindAll(".layer-style-drawer-actions button")[1].Click();

        var written = _session.LayerScopeWrites.Should().ContainSingle().Subject;
        PoleStyle(written)!.MarkerShape.Should().Be(MarkerShape.Diamond);
        Workspace.Preview.Should().BeNull();
    }

    [Fact]
    public void ARulesShape_IsPreviewedOnItsRuleOverride()
    {
        var prefix = $"style-rule-{_f.SteelRule.Id:N}";
        var drawer = RenderDrawer(_f.Pole.Id, _f.SteelRule.Id);

        drawer.Find($"#{prefix}-shape-star").Click();

        var rule = Workspace.Preview!.RuleOverrides.Single(r => r.RuleId == _f.SteelRule.Id);
        rule.StyleOverride!.MarkerShape.Should().Be(MarkerShape.Star);
        Checked(drawer, prefix).Should().Be($"{prefix}-shape-star");
    }

    [Fact]
    public void TheIconShape_ShowsItsPreview_UnderTheMapsOriginRule()
    {
        var drawer = RenderDrawer(_f.Pole.Id);
        drawer.FindAll("#style-type-icon-preview").Should().BeEmpty("a circle without an icon has nothing to preview");

        drawer.Find("#style-type-shape-icon").Click();

        drawer.Find("#style-type-icon-preview").TextContent.Trim().Should().Be("layerStyle.iconMissing");
    }

    [Fact]
    public void ATypeIcon_FromAnotherOrigin_IsRefusedInThePreview()
    {
        _f.Pole.MarkerShape = MarkerShape.Icon;
        _f.Wood.IconUrl = "https://evil.example.test/pole.png";

        var drawer = RenderDrawer(_f.Pole.Id);

        drawer.FindAll("#style-type-icon-preview img").Should().BeEmpty();
        drawer.Find("#style-type-icon-preview .marker-icon-refused").TextContent.Should().Contain("https://evil.example.test");
    }

    [Fact]
    public void ATypeIcon_FromThePagesOrigin_IsShownInThePreview()
    {
        _f.Wood.IconUrl = "/icons/pole.png";

        var drawer = RenderDrawer(_f.Pole.Id);

        Checked(drawer, "style-type").Should().Be("style-type-shape-icon", "an icon URL alone draws the icon");
        drawer.Find("#style-type-icon-preview img").GetAttribute("src").Should().Be("http://localhost/icons/pole.png");
    }

    [Fact]
    public void TheRulesSwatch_FollowsThePickedShape()
    {
        var drawer = RenderDrawer(_f.Pole.Id, _f.SteelRule.Id);

        drawer.Find("#style-type-shape-cross").Click();

        drawer.FindAll(".style-rule-card polygon.legend-swatch-shape").Should().NotBeEmpty("the rules inherit the type's shape");
    }
}
