using Bunit;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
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
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Layers;

/// <summary>
/// XD01-506 — <see cref="LayerStyleDrawer"/>: opens on the right tab (a class key on Classification, a rule key on
/// Symbology with that rule expanded), previews every edit through <see cref="LayerScopeWorkspace.SetPreview"/> without
/// marking anything dirty, Escape/Cancel drop the preview, Apply writes the draft over the latest scope (the open
/// Project's, else the ephemeral one), and Promote shows only for a writable source and a user holding both catalog
/// permissions.
/// </summary>
public sealed class LayerStyleDrawerTests : BunitContext
{
    private const string Coelba = StyleFixtures.Coelba;

    private readonly StyleFixtures _f = new();
    private readonly ProviderPool _pool = new();
    private readonly FakeLegendProjectSession _session = new();
    private readonly FakeCatalogWriter _writer = new();
    private readonly AssetType _siloPole = new() { Id = Guid.NewGuid(), Name = "Silo pole", AllowedGeometryType = GeometryType.Point };
    private int _closed;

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

    private sealed class FakeCatalogWriter : ILayerCatalogWriter
    {
        public List<(LayerStyleSource Source, LayerCatalogPromotionPlan Plan)> Writes { get; } = [];
        public Exception? Fail { get; set; }

        public Task WriteAsync(LayerStyleSource source, LayerCatalogPromotionPlan plan, CancellationToken ct)
        {
            Writes.Add((source, plan));
            return Fail is null ? Task.CompletedTask : Task.FromException(Fail);
        }
    }

    private sealed class PermissionAuthorization(params string[] permissions) : IGeoAuthorizationService
    {
        public Task<bool> HasPermissionAsync(string permissionCode, CancellationToken ct = default) =>
            Task.FromResult(permissions.Contains(permissionCode, StringComparer.Ordinal));

        public Task<bool> IsInRoleAsync(string roleName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> HasClaimAsync(string claimType, string? claimValue = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> EvaluatePolicyAsync(string policyName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> EvaluatePolicyAsync(AppPolicy policy, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AuthorizationContext> GetAuthorizationContextAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    public LayerStyleDrawerTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _pool.Add("Kernel REST", LegendRemoteProviderProxy.Create(_f.Catalog(), null, [_f.Pole, _f.Cable]), "rest");
        _pool.Add("COELBA", LegendRemoteProviderProxy.Create(new TestAssetProvider(), Coelba, [_siloPole]), "rest");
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

    private static Project General(ProjectLayerScope? scope = null) =>
        new() { Id = Guid.NewGuid(), Kind = ProjectKind.General, Name = "General", LayerScope = scope };

    private IRenderedComponent<LayerStyleDrawer> RenderDrawer(LayerLegendItemKey key, LayerStyleDrawerTab tab = LayerStyleDrawerTab.Symbology) =>
        Render<LayerStyleDrawer>(p => p
            .Add(d => d.Key, key)
            .Add(d => d.InitialTab, tab)
            .Add(d => d.OnClosed, () => _closed++));

    private IRenderedComponent<LayerStyleDrawer> RenderPole(LayerStyleDrawerTab tab = LayerStyleDrawerTab.Symbology) =>
        RenderDrawer(new LayerLegendItemKey(null, _f.Pole.Id), tab);

    private static string SelectedTab(IRenderedComponent<LayerStyleDrawer> drawer) =>
        drawer.FindAll("button[role='tab']").Single(t => string.Equals(t.GetAttribute("aria-selected"), "true", StringComparison.Ordinal)).TextContent.Trim();

    private static AngleSharp.Dom.IElement FooterButton(IRenderedComponent<LayerStyleDrawer> drawer, int index) =>
        drawer.FindAll(".layer-style-drawer-actions button")[index];

    private static void EditTypeColor(IRenderedComponent<LayerStyleDrawer> drawer, string color) =>
        drawer.Find("#style-type-color").Change(color);

    private ProjectLayerOverride? PoleOverride(ProjectLayerScope? scope) =>
        scope?.Overrides.SingleOrDefault(o => o.LayerId == _f.Pole.Id && o.TenantDomain is null);

    // ── Opening ──────────────────────────────────────────────────────────────

    [Fact]
    public void Opens_NonModal_OnTheInitialTab_ForTheKeysSource()
    {
        var drawer = RenderPole();

        var aside = drawer.Find("aside.layer-style-drawer");
        aside.GetAttribute("role").Should().Be("dialog");
        aside.GetAttribute("aria-modal").Should().Be("false");
        drawer.Find("#layer-style-drawer-title").TextContent.Should().Be("layerStyle.title:Pole");
        drawer.Find(".layer-style-drawer-heading .form-text").TextContent.Should().Be("map.legend.kernel");
        drawer.FindAll("button[role='tab']").Select(t => t.TextContent.Trim())
            .Should().Equal("layerStyle.tab.symbology", "layerStyle.tab.classification", "layerStyle.tab.scale");
        SelectedTab(drawer).Should().Be("layerStyle.tab.symbology");
        drawer.Find("[role='tabpanel']").GetAttribute("aria-labelledby").Should().Be("layer-style-tab-Symbology");
    }

    [Fact]
    public void Opens_OnTheScaleTab_WhenAskedTo()
    {
        var drawer = RenderPole(LayerStyleDrawerTab.ScaleAndLabels);

        SelectedTab(drawer).Should().Be("layerStyle.tab.scale");
    }

    [Fact]
    public void AClassKey_OpensTheClassificationTab()
    {
        var drawer = RenderDrawer(new LayerLegendItemKey(null, _f.Pole.Id, ClassIndex: 0), LayerStyleDrawerTab.Symbology);

        SelectedTab(drawer).Should().Be("layerStyle.tab.classification");
    }

    [Fact]
    public void ARuleKey_OpensSymbology_WithThatRuleExpanded()
    {
        var drawer = RenderDrawer(new LayerLegendItemKey(null, _f.Pole.Id, RuleId: _f.SteelRule.Id));

        SelectedTab(drawer).Should().Be("layerStyle.tab.symbology");
        drawer.FindAll($"#style-rule-{_f.SteelRule.Id:N}").Should().ContainSingle();
        drawer.FindAll($"#style-rule-{_f.WoodRule.Id:N}").Should().BeEmpty();
    }

    [Fact]
    public void TheTabs_FollowArrowKeys()
    {
        var drawer = RenderPole();

        drawer.FindAll("button[role='tab']")[0].KeyDown(new KeyboardEventArgs { Key = "ArrowRight" });
        SelectedTab(drawer).Should().Be("layerStyle.tab.classification");

        drawer.FindAll("button[role='tab']")[1].KeyDown(new KeyboardEventArgs { Key = "End" });
        SelectedTab(drawer).Should().Be("layerStyle.tab.scale");

        drawer.FindAll("button[role='tab']")[2].KeyDown(new KeyboardEventArgs { Key = "ArrowRight" });
        SelectedTab(drawer).Should().Be("layerStyle.tab.symbology", "it wraps around");
    }

    [Fact]
    public void AnAssetTypeNoEntryServes_SaysSo()
    {
        var drawer = RenderDrawer(new LayerLegendItemKey(null, Guid.NewGuid()));

        drawer.Find(".alert").TextContent.Should().Be("layerStyle.notFound");
        drawer.FindAll("button[role='tab']").Should().BeEmpty();
        drawer.Find("#layer-style-drawer-title").TextContent.Should().Be("layerStyle.titleNone");
    }

    // ── Live preview ─────────────────────────────────────────────────────────

    [Fact]
    public void AnEdit_IsPreviewed_WithoutMarkingAnythingDirty()
    {
        _session.Open(General());
        var drawer = RenderPole();
        Workspace.Preview.Should().BeNull("nothing is previewed before an edit");

        EditTypeColor(drawer, "#00ff00");

        PoleOverride(Workspace.Preview)!.Style!.Color.Should().Be("#00ff00");
        Workspace.Effective.Should().BeSameAs(Workspace.Preview);
        _session.IsDirty.Should().BeFalse();
        _session.LayerScopeWrites.Should().BeEmpty();
        Workspace.Ephemeral.Should().BeNull();
        _closed.Should().Be(0);
    }

    [Fact]
    public void LivePreviewOff_ClearsThePreview_AndStopsPreviewing_UntilOnAgain()
    {
        var drawer = RenderPole();
        drawer.Find("#layer-style-live-preview").HasAttribute("checked").Should().BeTrue("live preview is on by default");
        EditTypeColor(drawer, "#00ff00");

        drawer.Find("#layer-style-live-preview").Change(false);
        Workspace.Preview.Should().BeNull();
        EditTypeColor(drawer, "#0000ff");
        Workspace.Preview.Should().BeNull();

        drawer.Find("#layer-style-live-preview").Change(true);
        PoleOverride(Workspace.Preview)!.Style!.Color.Should().Be("#0000ff");
    }

    // ── Cancel / Escape ──────────────────────────────────────────────────────

    [Fact]
    public void Escape_DropsThePreview_AndCloses()
    {
        var drawer = RenderPole();
        EditTypeColor(drawer, "#00ff00");

        drawer.Find("aside.layer-style-drawer").KeyDown(new KeyboardEventArgs { Key = "Escape" });

        Workspace.Preview.Should().BeNull();
        _closed.Should().Be(1);
        Workspace.Ephemeral.Should().BeNull("Escape applies nothing");
    }

    [Fact]
    public void Cancel_DropsThePreview_AndCloses_ApplyingNothing()
    {
        _session.Open(General());
        var drawer = RenderPole();
        EditTypeColor(drawer, "#00ff00");

        FooterButton(drawer, 0).Click();

        Workspace.Preview.Should().BeNull();
        _closed.Should().Be(1);
        _session.LayerScopeWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task Disposing_DropsThePreview()
    {
        var drawer = RenderPole();
        EditTypeColor(drawer, "#00ff00");

        await DisposeComponentsAsync();

        Workspace.Preview.Should().BeNull();
    }

    // ── Apply ────────────────────────────────────────────────────────────────

    [Fact]
    public void Apply_WithAProject_SetsItsLayerScope_AndClearsThePreview()
    {
        _session.Open(General());
        var drawer = RenderPole();
        FooterButton(drawer, 1).TextContent.Trim().Should().Be("layerStyle.apply");
        EditTypeColor(drawer, "#00ff00");

        FooterButton(drawer, 1).Click();

        var written = _session.LayerScopeWrites.Should().ContainSingle().Subject;
        PoleOverride(written)!.Style!.Color.Should().Be("#00ff00");
        Workspace.Preview.Should().BeNull();
        _closed.Should().Be(1);
    }

    [Fact]
    public void Apply_WithoutAProject_KeepsTheScopeEphemeral()
    {
        var drawer = RenderPole();
        FooterButton(drawer, 1).TextContent.Trim().Should().Be("layerStyle.applyEphemeral");
        EditTypeColor(drawer, "#00ff00");

        FooterButton(drawer, 1).Click();

        PoleOverride(Workspace.Ephemeral)!.Style!.Color.Should().Be("#00ff00");
        Workspace.Preview.Should().BeNull();
        _session.LayerScopeWrites.Should().BeEmpty();
        _closed.Should().Be(1);
    }

    [Fact]
    public void Apply_KeepsALegendChangeMadeWhileTheDrawerWasOpen()
    {
        var drawer = RenderPole();
        EditTypeColor(drawer, "#00ff00");

        Workspace.Apply(new ProjectLayerScope { Overrides = [new ProjectLayerOverride { LayerId = _f.Pole.Id, Visible = false }] });

        drawer.WaitForAssertion(() => PoleOverride(Workspace.Preview).Should().NotBeNull());
        PoleOverride(Workspace.Preview)!.Visible.Should().BeFalse("the preview is redrawn over the new scope");
        FooterButton(drawer, 1).Click();
        var applied = PoleOverride(Workspace.Ephemeral)!;
        applied.Visible.Should().BeFalse();
        applied.Style!.Color.Should().Be("#00ff00");
    }

    // ── Promote ──────────────────────────────────────────────────────────────

    [Fact]
    public void Promote_IsHidden_WithoutAnAuthorizationService()
    {
        RenderPole().FindAll(".layer-style-drawer-actions button").Should().HaveCount(2);
    }

    [Fact]
    public void Promote_IsHidden_WithoutBothCatalogPermissions()
    {
        Services.AddSingleton<IGeoAuthorizationService>(new PermissionAuthorization("features:edit"));

        RenderPole().FindAll(".layer-style-drawer-actions button").Should().HaveCount(2);
    }

    [Fact]
    public void Promote_IsHidden_ForASilo_EvenWithThePermissions()
    {
        Services.AddSingleton<IGeoAuthorizationService>(new PermissionAuthorization("features:edit", "features:delete"));

        var drawer = RenderDrawer(new LayerLegendItemKey(Coelba, _siloPole.Id));

        drawer.Find(".layer-style-drawer-heading .form-text").TextContent.Should().Be(Coelba);
        drawer.FindAll(".layer-style-drawer-actions button").Should().HaveCount(2);
    }

    [Fact]
    public void Promote_AfterConfirming_WritesThePlan_ThenAppliesTheRest()
    {
        Services.AddSingleton<IGeoAuthorizationService>(new PermissionAuthorization("features:edit", "features:delete"));
        _session.Open(General());
        var drawer = RenderPole();
        EditTypeColor(drawer, "#00ff00");
        var promote = FooterButton(drawer, 2);
        promote.TextContent.Trim().Should().Be("layerStyle.promote");

        promote.Click();
        _writer.Writes.Should().BeEmpty("it asks for confirmation first");
        drawer.Find(".alert-warning").TextContent.Should().Contain("layerStyle.promoteConfirm");
        drawer.Find(".alert-warning button.btn-warning").Click();

        var (source, plan) = _writer.Writes.Should().ContainSingle().Subject;
        source.AssetType.Should().BeSameAs(_f.Pole);
        plan.AddLayers.Should().OnlyContain(l => l.Color == "#00ff00");
        _session.LayerScopeWrites.Should().ContainSingle();
        PoleOverride(_session.LayerScopeWrites[0]).Should().BeNull("the promoted color is the catalog's now");
        Workspace.Preview.Should().BeNull();
        _closed.Should().Be(1);
    }

    [Fact]
    public void Promote_AFailedWrite_IsShown_AndTheDrawerStaysOpen()
    {
        Services.AddSingleton<IGeoAuthorizationService>(new PermissionAuthorization("features:edit", "features:delete"));
        _writer.Fail = new HttpRequestException("refused");
        var drawer = RenderPole();
        EditTypeColor(drawer, "#00ff00");

        FooterButton(drawer, 2).Click();
        drawer.Find(".alert-warning button.btn-warning").Click();

        drawer.Find(".alert-danger").TextContent.Should().Be("layerStyle.promoteFailed:refused");
        drawer.FindAll(".alert-warning").Should().BeEmpty();
        _closed.Should().Be(0);
        Workspace.Ephemeral.Should().BeNull();
        PoleOverride(Workspace.Preview)!.Style!.Color.Should().Be("#00ff00", "the preview stays while the drawer is open");
    }
}
