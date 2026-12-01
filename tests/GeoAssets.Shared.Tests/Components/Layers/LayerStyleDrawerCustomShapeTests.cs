using Bunit;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Services;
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
using static GeoAssets.Shared.Tests.Services.CustomShapeFixtures;

namespace GeoAssets.Shared.Tests.Components.Layers;

/// <summary>
/// XD01-511 — Project shapes in the style drawer (<see cref="LayerStyleDrawer"/>, <see cref="LayerStyleFields"/>): the
/// picker offers the Project's library for the type and each rule, a picked shape is previewed and applied as
/// <see cref="MarkerShape.Custom"/> with its id, a rule shows the type's shape as inherited, a built-in shape drops the id,
/// ＋ creates a shape and picks it, and Promote's confirmation says a Project shape stays the Project's
/// (<c>#layer-style-promote-project-shapes</c>) — the catalog never receives it.
/// </summary>
public sealed class LayerStyleDrawerCustomShapeTests : BunitContext
{
    private readonly StyleFixtures _f = new();
    private readonly ProviderPool _pool = new();
    private readonly FakeLegendProjectSession _session = new();
    private readonly RecordingCatalogWriter _writer = new();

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

    private sealed class RecordingCatalogWriter : ILayerCatalogWriter
    {
        public List<LayerCatalogPromotionPlan> Plans { get; } = [];

        public Task WriteAsync(LayerStyleSource source, LayerCatalogPromotionPlan plan, CancellationToken ct)
        {
            Plans.Add(plan);
            return Task.CompletedTask;
        }
    }

    private sealed class CatalogEditor : IGeoAuthorizationService
    {
        public Task<bool> HasPermissionAsync(string permissionCode, CancellationToken ct = default) =>
            Task.FromResult(permissionCode is "features:edit" or "features:delete");

        public Task<bool> IsInRoleAsync(string roleName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> HasClaimAsync(string claimType, string? claimValue = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> EvaluatePolicyAsync(string policyName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> EvaluatePolicyAsync(AppPolicy policy, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AuthorizationContext> GetAuthorizationContextAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    public LayerStyleDrawerCustomShapeTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _pool.Add("Kernel REST", LegendRemoteProviderProxy.Create(_f.Catalog(), null, [_f.Pole, _f.Cable]), "rest");
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsLocalizer());
        Services.AddSingleton<IProviderPool>(_pool);
        Services.AddSingleton<IProjectSessionService>(_session);
        Services.AddSingleton<LayerScopeWorkspace>();
        Services.AddSingleton<ILayerCatalogWriter>(_writer);
        Services.AddSingleton<IAttributeClassificationClient>(new FakeClassificationClient());
        Services.AddSingleton(new MapLayerDisplayService(new RecordingMapInterop(), NullLogger<MapLayerDisplayService>.Instance));
        Services.AddSingleton<ICurrentMapContext>(new MapContext());
        Services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
    }

    private LayerScopeWorkspace Workspace => Services.GetRequiredService<LayerScopeWorkspace>();

    private string RulePrefix => $"style-rule-{_f.SteelRule.Id:N}";

    private void OpenProject(ProjectLayerScope scope) =>
        _session.Open(new Project { Id = Guid.NewGuid(), Kind = ProjectKind.General, Name = "General", LayerScope = scope });

    private static ProjectLayerScope Library(params ProjectLayerOverride[] overrides) =>
        new() { Overrides = [.. overrides], MarkerSymbols = [Recloser(), Pin()] };

    private IRenderedComponent<LayerStyleDrawer> RenderPole(Guid? ruleId = null) =>
        Render<LayerStyleDrawer>(p => p
            .Add(d => d.Key, new LayerLegendItemKey(null, _f.Pole.Id, ruleId))
            .Add(d => d.InitialTab, LayerStyleDrawerTab.Symbology)
            .Add(d => d.OnClosed, () => { }));

    private ProjectStyleOverride? PoleStyle(ProjectLayerScope? scope) =>
        scope?.Overrides.SingleOrDefault(o => o.LayerId == _f.Pole.Id && o.TenantDomain is null)?.Style;

    private ProjectStyleOverride? SteelStyle(ProjectLayerScope? scope) =>
        scope?.RuleOverrides.SingleOrDefault(o => o.RuleId == _f.SteelRule.Id)?.StyleOverride;

    private static IEnumerable<string?> Checked(IRenderedComponent<LayerStyleDrawer> drawer, string prefix) =>
        drawer.FindAll($"#{prefix}-shape [role='radio'][aria-checked='true'], #{prefix}-project-shapes [role='radio'][aria-checked='true']").Select(r => r.Id);

    private static AngleSharp.Dom.IElement FooterButton(IRenderedComponent<LayerStyleDrawer> drawer, int index) =>
        drawer.FindAll(".layer-style-drawer-actions button")[index];

    [Fact]
    public void ThePickers_OfferTheProjectsLibrary_ForTheTypeAndEachRule()
    {
        OpenProject(Library());

        var drawer = RenderPole();

        drawer.Find("#style-type-project-shapes").QuerySelectorAll("[role='radio']").Select(r => r.Id)
            .Should().Equal($"style-type-shape-custom-{RecloserId:N}", $"style-type-shape-custom-{PinId:N}");
        RenderPole(_f.SteelRule.Id).Find($"#{RulePrefix}-project-shapes").QuerySelectorAll("[role='radio']").Should().HaveCount(2);
    }

    [Fact]
    public void PickingAProjectShape_PreviewsItAsCustomWithItsId_ThenApplyWritesIt()
    {
        OpenProject(Library());
        var drawer = RenderPole();

        drawer.Find($"#style-type-shape-custom-{PinId:N}").Click();

        PoleStyle(Workspace.Preview).Should().BeEquivalentTo(new { MarkerShape = MarkerShape.Custom, MarkerSymbolId = PinId });
        Checked(drawer, "style-type").Should().Equal($"style-type-shape-custom-{PinId:N}");
        _session.LayerScopeWrites.Should().BeEmpty("a preview isn't a change");

        FooterButton(drawer, 1).Click();

        var written = _session.LayerScopeWrites.Should().ContainSingle().Subject;
        PoleStyle(written).Should().BeEquivalentTo(new { MarkerShape = MarkerShape.Custom, MarkerSymbolId = PinId });
        written.MarkerSymbols.Select(s => s.Id).Should().Equal(RecloserId, PinId);
    }

    [Fact]
    public void ABuiltInShapeAfterAProjectShape_DropsItsId()
    {
        OpenProject(Library(new ProjectLayerOverride { LayerId = _f.Pole.Id, Visible = true, Style = Custom(RecloserId) }));
        var drawer = RenderPole();
        Checked(drawer, "style-type").Should().Equal($"style-type-shape-custom-{RecloserId:N}");

        drawer.Find("#style-type-shape-star").Click();

        PoleStyle(Workspace.Preview).Should().BeEquivalentTo(new { MarkerShape = MarkerShape.Star, MarkerSymbolId = (Guid?)null });
        Checked(drawer, "style-type").Should().Equal("style-type-shape-star");
    }

    [Fact]
    public void ARule_ShowsTheTypesProjectShapeAsInherited_AndPicksItsOwn()
    {
        OpenProject(Library(new ProjectLayerOverride { LayerId = _f.Pole.Id, Visible = true, Style = Custom(RecloserId) }));
        var drawer = RenderPole(_f.SteelRule.Id);

        Checked(drawer, RulePrefix).Should().Equal($"{RulePrefix}-shape-custom-{RecloserId:N}");
        drawer.Find($"#{RulePrefix}-shape-custom-{PinId:N}").Click();

        SteelStyle(Workspace.Preview).Should().BeEquivalentTo(new { MarkerShape = MarkerShape.Custom, MarkerSymbolId = PinId });
        Checked(drawer, RulePrefix).Should().Equal($"{RulePrefix}-shape-custom-{PinId:N}");
    }

    [Fact]
    public void Plus_CreatesAShapeAndPicksIt_WithoutAProject()
    {
        var drawer = RenderPole();

        drawer.Find("#style-type-shape-new").Click();
        drawer.Find("#style-type-shape-editor-name").Change("Switch");
        drawer.Find("#style-type-shape-editor-template").Change("switch");
        drawer.Find("#style-type-shape-editor-save").Click();

        var created = Workspace.Ephemeral!.MarkerSymbols.Should().ContainSingle().Subject;
        created.Name.Should().Be("Switch");
        PoleStyle(Workspace.Preview).Should().BeEquivalentTo(new { MarkerShape = MarkerShape.Custom, MarkerSymbolId = created.Id });
        drawer.FindAll($"#style-type-shape-custom-{created.Id:N}").Should().ContainSingle("the picker lists it at once");
        Checked(drawer, "style-type").Should().Equal($"style-type-shape-custom-{created.Id:N}");
    }

    [Fact]
    public void PromoteConfirmation_SaysAProjectShapeStaysTheProjects_AndTheCatalogNeverGetsIt()
    {
        Services.AddSingleton<IGeoAuthorizationService>(new CatalogEditor());
        OpenProject(Library());
        var drawer = RenderPole();
        drawer.Find($"#style-type-shape-custom-{RecloserId:N}").Click();
        drawer.Find("#style-type-color").Change("#00ff00");

        FooterButton(drawer, 2).Click();

        drawer.Find("#layer-style-promote-project-shapes").TextContent.Should().Be("layerStyle.promoteKeepsProjectShapes");
        drawer.Find(".alert-warning button.btn-warning").Click();

        var plan = _writer.Plans.Should().ContainSingle().Subject;
        plan.AddLayers.Should().NotBeEmpty().And.OnlyContain(l => l.Color == "#00ff00" && l.MarkerShape != MarkerShape.Custom);
        var written = _session.LayerScopeWrites.Should().ContainSingle().Subject;
        PoleStyle(written).Should().BeEquivalentTo(new { MarkerShape = MarkerShape.Custom, MarkerSymbolId = RecloserId, Color = (string?)null });
    }

    [Fact]
    public void PromoteConfirmation_WithoutAProjectShape_HasNoNote()
    {
        Services.AddSingleton<IGeoAuthorizationService>(new CatalogEditor());
        OpenProject(Library());
        var drawer = RenderPole();
        drawer.Find("#style-type-color").Change("#00ff00");

        FooterButton(drawer, 2).Click();

        drawer.Find(".alert-warning").TextContent.Should().Contain("layerStyle.promoteConfirm");
        drawer.FindAll("#layer-style-promote-project-shapes").Should().BeEmpty();
    }
}
