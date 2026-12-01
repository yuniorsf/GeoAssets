using AngleSharp.Dom;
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
/// XD01-510 — the style drawer's icon tint switch (<see cref="LayerStyleFields"/>, <c>{IdPrefix}-icon-tint</c>): a labelled
/// <c>role="switch"</c> described by <c>{IdPrefix}-icon-tint-help</c>, checked by the override's tint else the inherited one;
/// toggling it previews the tint (<see cref="LayerScopeWorkspace.SetPreview"/>, never dirty) for the type or one rule and
/// tints the icon preview; ↺ (only while the override sets one) drops it; Apply writes it.
/// </summary>
public sealed class LayerStyleDrawerIconTintTests : BunitContext
{
    private const string Prefix = "style-type";

    private readonly StyleFixtures _f = new();
    private readonly ProviderPool _pool = new();
    private readonly FakeLegendProjectSession _session = new();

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

    private sealed class NoCatalogWriter : ILayerCatalogWriter
    {
        public Task WriteAsync(LayerStyleSource source, LayerCatalogPromotionPlan plan, CancellationToken ct) => Task.CompletedTask;
    }

    public LayerStyleDrawerIconTintTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _f.Wood.IconUrl = "/icons/pole.svg";
        _pool.Add("Kernel REST", LegendRemoteProviderProxy.Create(_f.Catalog(), null, [_f.Pole, _f.Cable]), "rest");
        Services.AddSingleton<IJsonStringLocalizer>(new KeyLocalizer());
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

    private static IElement Switch(IRenderedComponent<LayerStyleDrawer> drawer, string prefix = Prefix) => drawer.Find($"#{prefix}-icon-tint");

    private static bool IsChecked(IElement input) => input.HasAttribute("checked");

    private static IReadOnlyList<IElement> Resets(IRenderedComponent<LayerStyleDrawer> drawer, string prefix = Prefix) =>
        [.. drawer.Find($"#{prefix}-icon-tint").ParentElement!.ParentElement!.QuerySelectorAll(".style-field-reset")];

    private void OpenProject() => _session.Open(new Project { Id = Guid.NewGuid(), Kind = ProjectKind.General, Name = "General" });

    [Fact]
    public void APointType_HasTheSwitch_LabelledAndDescribed_Unchecked()
    {
        var drawer = RenderDrawer(_f.Pole.Id);

        var input = Switch(drawer);
        input.GetAttribute("type").Should().Be("checkbox");
        input.GetAttribute("role").Should().Be("switch");
        input.GetAttribute("aria-describedby").Should().Be($"{Prefix}-icon-tint-help");
        IsChecked(input).Should().BeFalse("nothing tints the icon");
        drawer.Find($"label[for='{Prefix}-icon-tint']").TextContent.Should().Be("layerStyle.iconTint");
        drawer.Find($"#{Prefix}-icon-tint-help").TextContent.Should().Be("layerStyle.iconTintHelp");
        Resets(drawer).Should().BeEmpty("the override sets no tint");
    }

    [Fact]
    public void ALineType_HasNoSwitch() => RenderDrawer(_f.Cable.Id).FindAll($"#{Prefix}-icon-tint").Should().BeEmpty();

    [Fact]
    public void ATintedCatalog_ShowsTheSwitchChecked_AsInherited()
    {
        _f.Wood.IconTint = true;

        var drawer = RenderDrawer(_f.Pole.Id);

        IsChecked(Switch(drawer)).Should().BeTrue();
        Resets(drawer).Should().BeEmpty("inherited, not set");
        drawer.FindAll($"#{Prefix}-icon-preview .marker-icon-preview-tinted").Should().ContainSingle();
    }

    [Fact]
    public void TurningItOn_PreviewsTheTint_TintsThePreview_WithoutMarkingAnythingDirty()
    {
        OpenProject();
        var drawer = RenderDrawer(_f.Pole.Id);
        drawer.Find($"#{Prefix}-icon-preview img").Should().NotBeNull("untinted: the image");

        Switch(drawer).Change(true);

        PoleStyle(Workspace.Preview)!.IconTint.Should().BeTrue();
        IsChecked(Switch(drawer)).Should().BeTrue();
        var silhouette = drawer.Find($"#{Prefix}-icon-preview .marker-icon-preview-tinted .marker-icon-preview-silhouette");
        silhouette.GetAttribute("style").Should().StartWith($"background-color:{_f.Wood.Color};");
        drawer.FindAll($"#{Prefix}-icon-preview img").Should().BeEmpty();
        _session.IsDirty.Should().BeFalse();
        _session.LayerScopeWrites.Should().BeEmpty();
    }

    [Fact]
    public void ThePreview_TakesTheOverridesColor()
    {
        var drawer = RenderDrawer(_f.Pole.Id);
        Switch(drawer).Change(true);

        drawer.Find($"#{Prefix}-color").Change("#123456");

        drawer.Find(".marker-icon-preview-silhouette").GetAttribute("style").Should().StartWith("background-color:#123456;");
    }

    [Fact]
    public void TurningItOff_OverATintedCatalog_SetsAnExplicitFalse()
    {
        _f.Wood.IconTint = true;
        var drawer = RenderDrawer(_f.Pole.Id);

        Switch(drawer).Change(false);

        PoleStyle(Workspace.Preview)!.IconTint.Should().BeFalse("false replaces the inherited true");
        IsChecked(Switch(drawer)).Should().BeFalse();
        Resets(drawer).Should().ContainSingle();
        drawer.FindAll($"#{Prefix}-icon-preview .marker-icon-preview-tinted").Should().BeEmpty();
    }

    [Fact]
    public void TheResetButton_DropsTheTint_BackToTheInherited()
    {
        var drawer = RenderDrawer(_f.Pole.Id);
        Switch(drawer).Change(true);
        var reset = Resets(drawer).Should().ContainSingle().Subject;
        reset.GetAttribute("aria-label").Should().Be("layerStyle.inherit");

        reset.Click();

        PoleStyle(Workspace.Preview)?.IconTint.Should().BeNull();
        IsChecked(Switch(drawer)).Should().BeFalse();
        Resets(drawer).Should().BeEmpty();
    }

    [Fact]
    public void Apply_WritesTheTint()
    {
        OpenProject();
        var drawer = RenderDrawer(_f.Pole.Id);
        Switch(drawer).Change(true);

        drawer.FindAll(".layer-style-drawer-actions button")[1].Click();

        var written = _session.LayerScopeWrites.Should().ContainSingle().Subject;
        PoleStyle(written)!.IconTint.Should().BeTrue();
        Workspace.Preview.Should().BeNull();
    }

    [Fact]
    public void ARulesTint_IsPreviewedOnItsRuleOverride_TheTypesUntouched()
    {
        var prefix = $"style-rule-{_f.SteelRule.Id:N}";
        var drawer = RenderDrawer(_f.Pole.Id, _f.SteelRule.Id);

        Switch(drawer, prefix).Change(true);

        var rule = Workspace.Preview!.RuleOverrides.Single(r => r.RuleId == _f.SteelRule.Id);
        rule.StyleOverride!.IconTint.Should().BeTrue();
        PoleStyle(Workspace.Preview)?.IconTint.Should().BeNull();
        IsChecked(Switch(drawer, prefix)).Should().BeTrue();
        IsChecked(Switch(drawer)).Should().BeFalse();
    }

    [Fact]
    public void TheTypesTint_ReachesTheRulesSwatches()
    {
        _f.Steel.IconUrl = "/icons/steel.svg";
        var drawer = RenderDrawer(_f.Pole.Id, _f.SteelRule.Id);

        Switch(drawer).Change(true);

        drawer.FindAll(".style-rule-card .legend-swatch-tinted").Should().NotBeEmpty("the rules inherit the type's icon and tint");
    }
}
