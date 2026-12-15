using Bunit;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Providers;
using GeoAssets.Core.Services;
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
/// XD01-688 — <see cref="MapWorkspace"/> frames a selected feature against the map area the properties panel leaves visible,
/// so it asks the map to pan only once the panel is on the page: a selection that isn't a fresh drawing pans after the render
/// that shows <c>.properties-panel</c>, once per selection; a freshly drawn feature (<see cref="IFeatureSelectionState.IsNew"/>)
/// and a cleared selection never pan.
/// </summary>
public sealed class MapWorkspaceFeatureFramingTests : BunitContext
{
    private readonly ProviderPool _pool = new();
    private readonly TestAssetProvider _kernel = new();
    private readonly DrawRecordingMapInterop _map = new();
    private readonly FeatureSelectionState _selection = new();
    private readonly AssetType _pole = new() { Name = "Pole", AllowedGeometryType = GeometryType.Point };

    public MapWorkspaceFeatureFramingTests()
    {
        // Before the kernel entry is activated: the proxy follows the pool's changes from its construction on.
        var repository = new ActiveAssetProvider(_pool);
        _kernel.AddAssetType(_pole);
        var kernelEntry = _pool.Add("Kernel", _kernel);
        _pool.SetActive(kernelEntry.Id);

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
        Services.AddSingleton<IPendingDrawTypeState>(new PendingDrawTypeState());
        Services.AddSingleton<IMapToolPreferenceStore>(new MemoryMapToolPreferenceStore());
        Services.AddSingleton<IFeatureSelectionState>(_selection);
        Services.AddSingleton<IMapSelectionSet>(selectionSet);
        Services.AddSingleton<IMapSelectionResolver>(new EmptySelectionResolver());
        Services.AddSingleton<IMapSelectionInterop>(new ToolRecordingSelectionInterop());
        Services.AddSingleton(new MapSelectionFenceMemory(selectionSet));
        Services.AddSingleton<IProjectSessionService>(session);
        Services.AddSingleton(new LayerScopeWorkspace(session));
        Services.AddSingleton(new ProviderMapLayerRendererChain([]));
        Services.AddSingleton<MapLayerDisplayService>();
        Services.AddSingleton<IReferenceFeatureClient>(new FakeReferenceFeatureClient());
        Services.AddSingleton<ICrossOrgEntitlementsService>(new FakeEntitlements(new CrossOrgEntitlementsDto([], [])));
        Services.AddSingleton<IGeoAuthorizationService>(new PermissionListAuthorization("features:edit"));
        Services.AddSingleton<ReferenceLayerService>();
        Services.AddSingleton<IMapTileAccessProvider>(new UnusedTileAccess());
        Services.AddSingleton<IFeatureActionsClient>(new NoFeatureActions());
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private GeoFeature Pole(string id, double lon = -69.9, double lat = 18.5)
    {
        var feature = new GeoFeature { Id = id, Geometry = new GeoPoint(lon, lat) };
        feature.Properties.AssetTypeId = _pole.Id.ToString();
        return feature;
    }

    /// <summary>Renders the workspace and records, for every pan it asks for, whether the properties panel had rendered by then.</summary>
    private (IRenderedComponent<MapWorkspace> Cut, List<(string FeatureId, bool PanelRendered)> Pans) RenderWorkspace()
    {
        var cut = Render<MapWorkspace>();
        var pans = new List<(string, bool)>();
        _map.Panning = id => pans.Add((id, cut.FindAll(".properties-panel").Count == 1));
        _map.Reset();
        return (cut, pans);
    }

    [Fact]
    public async Task A_selected_feature_pans_only_after_the_properties_panel_has_rendered()
    {
        var (cut, pans) = RenderWorkspace();
        cut.FindAll(".properties-panel").Should().BeEmpty();

        await cut.InvokeAsync(() => _selection.Select(Pole("pole-1")));

        cut.WaitForAssertion(() => pans.Should().ContainSingle());
        pans[0].Should().Be(("pole-1", true), "the map measures what the panel covers, so the pan waits for the panel to be on the page");
        _map.PanCalls.Should().Equal("pan:pole-1");
    }

    [Fact]
    public async Task A_selection_pans_once_and_a_later_render_does_not_pan_again()
    {
        var (cut, pans) = RenderWorkspace();
        await cut.InvokeAsync(() => _selection.Select(Pole("pole-1")));
        cut.WaitForAssertion(() => pans.Should().ContainSingle());

        cut.Render();
        await cut.InvokeAsync(() => cut.Instance.FitToExtentAsync(null));
        cut.Render();

        _map.PanCalls.Should().Equal("pan:pole-1");
    }

    [Fact]
    public async Task Selecting_another_feature_pans_to_it_with_the_panel_still_shown()
    {
        var (cut, pans) = RenderWorkspace();
        await cut.InvokeAsync(() => _selection.Select(Pole("pole-1")));
        cut.WaitForAssertion(() => pans.Should().ContainSingle());

        await cut.InvokeAsync(() => _selection.Select(Pole("pole-2", -69.8, 18.6)));

        cut.WaitForAssertion(() => pans.Should().HaveCount(2));
        pans[1].Should().Be(("pole-2", true));
        _map.PanCalls.Should().Equal("pan:pole-1", "pan:pole-2");
    }

    [Fact]
    public async Task A_freshly_drawn_feature_does_not_pan()
    {
        var (cut, pans) = RenderWorkspace();

        await cut.InvokeAsync(() => _selection.Select(Pole("drawn-1"), isNew: true));

        cut.WaitForAssertion(() => cut.FindAll(".properties-panel").Should().ContainSingle());
        cut.Render();
        pans.Should().BeEmpty("a feature drawn on the map is already where the user is looking");
        _map.PanCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task A_feature_drawn_on_the_map_does_not_pan()
    {
        var (cut, _) = RenderWorkspace();
        var drawn = GeoJsonSerializer.SerializeFeature(new GeoFeature { Id = "drawn-2", Geometry = new GeoPoint(-69.9, 18.5) });

        await cut.InvokeAsync(() => cut.FindComponent<MapContainer>().Instance.OnFeatureDrawnFromJs(drawn));

        cut.WaitForAssertion(() => cut.FindAll(".properties-panel").Should().ContainSingle());
        _selection.IsNew.Should().BeTrue();
        cut.Render();
        _map.PanCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Clearing_the_selection_closes_the_panel_without_panning()
    {
        var (cut, pans) = RenderWorkspace();
        await cut.InvokeAsync(() => _selection.Select(Pole("pole-1")));
        cut.WaitForAssertion(() => pans.Should().ContainSingle());

        await cut.InvokeAsync(_selection.Clear);

        cut.WaitForAssertion(() => cut.FindAll(".properties-panel").Should().BeEmpty());
        cut.Render();
        _map.PanCalls.Should().Equal("pan:pole-1");
    }
}
