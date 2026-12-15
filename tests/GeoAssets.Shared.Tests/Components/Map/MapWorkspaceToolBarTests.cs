using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Providers;
using GeoAssets.Core.Services;
using GeoAssets.Identity.Authentication;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Shared.Components.Map;
using GeoAssets.Shared.Interfaces;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.FeatureActions;
using GeoAssets.Shared.Services.LayerLegend;
using GeoAssets.Shared.Services.ReferenceLayers;
using GeoAssets.Shared.Services.Rendering;
using GeoAssets.Shared.Tests.Services.LayerLegend;
using GeoAssets.Shared.Tests.Services.ReferenceLayers;
using GeoAssets.Shared.Tests.Services.Rendering;
using GeoAssets.Shared.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Map;

/// <summary>
/// XD01-687 — <see cref="MapWorkspace"/> with its real children (map, tool bar, properties panel, context menu): it renders
/// the one <see cref="MapToolBar"/> and none of the old bars, tells the bar why Draw is disabled on the active entry (a silo
/// without write access, a read-only entry, no <c>features:edit</c>) and follows the active entry as it changes, keeps the
/// bar's choices per signed-in user and tenant, and a feature drawn on the map opens the properties panel with the bar back in
/// Navigate.
/// </summary>
public sealed class MapWorkspaceToolBarTests : BunitContext
{
    private const string Silo = "cemar.local";

    private readonly ProviderPool _pool = new();
    private readonly TestAssetProvider _kernel = new();
    private readonly DrawRecordingMapInterop _map = new();
    private readonly PendingDrawTypeState _pending = new();
    private readonly MemoryMapToolPreferenceStore _store = new();
    private readonly FeatureSelectionState _selection = new();
    private readonly ToolRecordingSelectionInterop _selectionInterop = new();
    private readonly PermissionListAuthorization _authorization = new("features:edit");
    private readonly AssetType _pole = new() { Name = "Pole", AllowedGeometryType = GeometryType.Point };
    private readonly ProviderEntry _kernelEntry;

    public MapWorkspaceToolBarTests()
    {
        // Before the kernel entry is activated: the proxy follows the pool's changes from its construction on.
        var repository = new ActiveAssetProvider(_pool);
        _kernel.AddAssetType(_pole);
        _kernelEntry = _pool.Add("Kernel", _kernel);
        _pool.SetActive(_kernelEntry.Id);

        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        var session = new FakeLegendProjectSession();
        var selectionSet = new MapSelectionSet();

        Services.AddSingleton<TimeProvider>(time);
        Services.AddIdBadgeServices(time);
        Services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        Services.AddSingleton<IJsonStringLocalizer>(new EchoLocalizer());
        Services.AddSingleton<IProviderPool>(_pool);
        Services.AddSingleton<IAssetProvider>(repository);
        Services.AddSingleton<IStorageService>(new EmptyMapStorage());
        // An instance, not a factory: the workspace disposes it (asynchronously) itself, the container must not.
        Services.AddSingleton(new AssetService(repository, new EmptyMapStorage(), time));
        Services.AddSingleton<IMapInterop>(_map);
        Services.AddSingleton<IPendingDrawTypeState>(_pending);
        Services.AddSingleton<IMapToolPreferenceStore>(_store);
        Services.AddSingleton<IFeatureSelectionState>(_selection);
        Services.AddSingleton<IMapSelectionSet>(selectionSet);
        Services.AddSingleton<IMapSelectionResolver>(new EmptySelectionResolver());
        Services.AddSingleton<IMapSelectionInterop>(_selectionInterop);
        Services.AddSingleton(new MapSelectionFenceMemory(selectionSet));
        Services.AddSingleton<IProjectSessionService>(session);
        Services.AddSingleton(new LayerScopeWorkspace(session));
        Services.AddSingleton(new ProviderMapLayerRendererChain([]));
        Services.AddSingleton<MapLayerDisplayService>();
        Services.AddSingleton<IReferenceFeatureClient>(new FakeReferenceFeatureClient());
        Services.AddSingleton<ICrossOrgEntitlementsService>(new FakeEntitlements(new CrossOrgEntitlementsDto([], [])));
        Services.AddSingleton<IGeoAuthorizationService>(_authorization);
        Services.AddSingleton<ReferenceLayerService>();
        Services.AddSingleton<IMapTileAccessProvider>(new UnusedTileAccess());
        Services.AddSingleton<IFeatureActionsClient>(new NoFeatureActions());
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private IRenderedComponent<MapWorkspace> RenderWorkspace() => Render<MapWorkspace>();

    private static IElement Bar(IRenderedComponent<MapWorkspace> cut) => cut.Find(".map-tool-dock .map-tool-bar");

    private static string ModeOf(IRenderedComponent<MapWorkspace> cut) => Bar(cut).GetAttribute("data-mode")!;

    private static IElement Draw(IRenderedComponent<MapWorkspace> cut) =>
        cut.Find(".map-tool-bar .map-tool-segment[data-segment=\"draw\"]");

    /// <summary>Makes <paramref name="provider"/> the active entry, as the provider panel does.</summary>
    private Task ActivateAsync(IRenderedComponent<MapWorkspace> cut, IAssetProvider provider)
    {
        var entry = _pool.Add(provider.GetType().Name, provider);
        return cut.InvokeAsync(() => _pool.SetActive(entry.Id));
    }

    /// <summary>Arms a typed Draw of the Pole type from the bar's Draw menu.</summary>
    private void ArmPole(IRenderedComponent<MapWorkspace> cut)
    {
        cut.Find(".map-tool-caret[data-menu=\"draw\"]").Click();
        cut.Find($".map-draw-item[data-type-id=\"{_pole.Id}\"]").Click();
    }

    private static KernelLayerProvider SiloEntry(SiloFeatureWriteAccess access, ProviderRenderCapabilities capabilities = KernelLayerProvider.Kernel) =>
        new(capabilities, "https://gw.example/api/geoassets/", Silo) { WriteAccess = access };

    private static SiloFeatureWriteAccess Writer => new(new FeatureWriteAccess(true, null), new FeatureWriteAccess(true, null));

    private static void ShouldBeDisabledFor(IElement draw, string reasonKey)
    {
        draw.HasAttribute("disabled").Should().BeTrue();
        draw.GetAttribute("title").Should().Be(reasonKey);
        draw.GetAttribute("aria-description").Should().Be(reasonKey);
    }

    // ── The bar ──────────────────────────────────────────────────────────────

    [Fact]
    public void The_workspace_renders_the_one_tool_bar_and_none_of_the_old_ones()
    {
        var cut = RenderWorkspace();

        cut.FindAll(".map-tool-bar").Should().ContainSingle();
        Bar(cut).GetAttribute("role").Should().Be("toolbar");
        ModeOf(cut).Should().Be("navigate");
        cut.FindAll(".draw-toolbar").Should().BeEmpty();
        cut.FindAll(".selection-toolbar").Should().BeEmpty();
        Draw(cut).HasAttribute("disabled").Should().BeFalse("the kernel entry may be edited and the caller holds features:edit");
        _authorization.Asked.Should().Contain("features:edit");
    }

    [Fact]
    public void The_bar_attaches_its_shortcuts_to_the_workspace_map()
    {
        RenderWorkspace();

        var attach = JSInterop.Invocations.Where(i => string.Equals(i.Identifier, "GeoAssets.mapToolShortcuts.attach", StringComparison.Ordinal)).ToList();
        attach.Should().ContainSingle();
        attach[0].Arguments[1].Should().Be("geoassets-map");
    }

    // ── Draw disabled on the active entry ────────────────────────────────────

    [Fact]
    public async Task A_silo_entry_without_write_access_shows_Draw_disabled_with_its_reason()
    {
        var cut = RenderWorkspace();

        await ActivateAsync(cut, SiloEntry(SiloFeatureWriteAccess.None, KernelLayerProvider.Kernel & ~ProviderRenderCapabilities.InteractiveEditing));

        cut.WaitForAssertion(() => ShouldBeDisabledFor(Draw(cut), "map.tools.draw.disabled.noWriteAccess"));
        cut.Find(".map-tool-caret[data-menu=\"draw\"]").HasAttribute("disabled").Should().BeTrue("a disabled Draw offers no menu");
    }

    [Fact]
    public async Task A_silo_entry_with_write_access_enables_Draw_without_asking_for_the_home_permission()
    {
        _authorization.Permissions.Clear();
        var cut = RenderWorkspace();
        ShouldBeDisabledFor(Draw(cut), "map.tools.draw.disabled.noPermission");

        await ActivateAsync(cut, SiloEntry(Writer));

        cut.WaitForAssertion(() => Draw(cut).HasAttribute("disabled").Should().BeFalse(
            "a silo's write access alone decides: a scoped-role grant holds features:edit on the silo's owner, not at home"));
    }

    [Fact]
    public async Task A_read_only_entry_shows_Draw_disabled_as_read_only()
    {
        var cut = RenderWorkspace();

        await ActivateAsync(cut, new CapabilityDeclaringLayerProvider(ProviderRenderCapabilities.RasterTiles));

        cut.WaitForAssertion(() => ShouldBeDisabledFor(Draw(cut), "map.tools.draw.disabled.readOnlyEntry"));
    }

    [Fact]
    public void Without_features_edit_Draw_is_disabled_for_lack_of_permission()
    {
        _authorization.Permissions.Clear();

        var cut = RenderWorkspace();

        ShouldBeDisabledFor(Draw(cut), "map.tools.draw.disabled.noPermission");
    }

    [Fact]
    public async Task Draw_comes_back_when_the_kernel_entry_is_active_again()
    {
        var cut = RenderWorkspace();
        await ActivateAsync(cut, SiloEntry(SiloFeatureWriteAccess.None));
        cut.WaitForAssertion(() => Draw(cut).HasAttribute("disabled").Should().BeTrue());

        await cut.InvokeAsync(() => _pool.SetActive(_kernelEntry.Id));

        cut.WaitForAssertion(() => Draw(cut).HasAttribute("disabled").Should().BeFalse());
    }

    [Fact]
    public async Task An_armed_Draw_returns_to_Navigate_when_the_active_entry_becomes_read_only()
    {
        var cut = RenderWorkspace();
        ArmPole(cut);
        ModeOf(cut).Should().Be("draw");
        _map.Reset();

        await ActivateAsync(cut, SiloEntry(SiloFeatureWriteAccess.None));

        cut.WaitForAssertion(() => ModeOf(cut).Should().Be("navigate"));
        _map.DrawCalls.Should().Contain("disable", "the drawing armed on the old entry is ended on the map too");
        _pending.AssetTypeId.Should().BeNull();
    }

    // ── Remembered choices ───────────────────────────────────────────────────

    [Fact]
    public async Task The_bar_reads_its_choices_under_the_signed_in_user_and_the_active_tenant()
    {
        Services.AddSingleton<ICurrentUserAccessor>(new FixedCurrentUser("user-7"));

        var cut = RenderWorkspace();
        cut.WaitForAssertion(() => _store.Reads.Should().Contain(MapToolBarLogic.PreferencesKey("user-7", null)));

        await ActivateAsync(cut, SiloEntry(Writer));

        cut.WaitForAssertion(() => _store.Reads.Should().Contain(MapToolBarLogic.PreferencesKey("user-7", Silo)));
    }

    // ── Selection tools ──────────────────────────────────────────────────────

    [Fact]
    public void Select_arms_the_click_tool_on_the_map_and_Navigate_disarms_it()
    {
        var cut = RenderWorkspace();

        cut.Find(".map-tool-segment[data-segment=\"select\"]").Click();

        ModeOf(cut).Should().Be("select");
        _selectionInterop.Tools.Should().Equal(MapSelectionTool.ClickToggle);

        cut.Find(".map-tool-segment[data-segment=\"navigate\"]").Click();

        ModeOf(cut).Should().Be("navigate");
        _selectionInterop.Tools.Should().Equal(MapSelectionTool.ClickToggle, MapSelectionTool.None);
    }

    // ── Drawing a feature ────────────────────────────────────────────────────

    [Fact]
    public async Task A_drawn_feature_opens_the_form_and_the_bar_returns_to_Navigate()
    {
        var cut = RenderWorkspace();
        ArmPole(cut);
        ModeOf(cut).Should().Be("draw");
        _map.DrawCalls.Should().Equal("enable:Point");
        cut.FindAll(".properties-panel").Should().BeEmpty();

        var drawn = GeoJsonSerializer.SerializeFeature(new GeoFeature { Id = "drawn-1", Geometry = new GeoPoint(-69.9, 18.5) });
        await cut.InvokeAsync(() => cut.FindComponent<MapContainer>().Instance.OnFeatureDrawnFromJs(drawn));

        cut.WaitForAssertion(() => cut.FindAll(".properties-panel").Should().ContainSingle());
        _selection.Selected!.Id.Should().Be("drawn-1");
        _selection.Selected.Properties.AssetTypeId.Should().Be(_pole.Id.ToString());
        _selection.IsNew.Should().BeTrue();
        ModeOf(cut).Should().Be("navigate");
        cut.FindComponent<MapToolBar>().Instance.Mode.Should().Be(MapToolMode.Navigate);
        _pending.AssetTypeId.Should().BeNull();
        cut.Find(".map-tool-dock").ClassList.Should().Contain("map-tool-dock-beside-panel");
    }
}
