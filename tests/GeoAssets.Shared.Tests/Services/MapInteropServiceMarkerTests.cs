using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Services;
using GeoAssets.Identity.Authentication;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.LayerScope;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.JSInterop;
using Xunit;

namespace GeoAssets.Shared.Tests.Services;

/// <summary>
/// XD01-509 — <see cref="MapInteropService"/> and point markers: the Leaflet <c>initializeMap</c> gains its sixth argument
/// (the gateway's base URL and the icon origins) only when there is one of them, exactly as before otherwise; MapLibre's
/// options carry the normalized <see cref="MapLibreOptions.IconOrigins"/> (an invalid entry ignored, with a warning); a type
/// with its own marker styles its features without any layer; and a shown tile set is followed by the catalog's markers
/// (<c>applyProjectLayerScope</c>) only when some provider's marker isn't a circle.
/// </summary>
public sealed class MapInteropServiceMarkerTests
{
    private const string Div = "map1";
    private static readonly Uri Gateway = new("https://gw.example.test/");

    private sealed class RecordingJsRuntime : IJSRuntime
    {
        public List<(string Identifier, object?[] Args)> Calls { get; } = [];

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            Calls.Add((identifier, args ?? []));
            return ValueTask.FromResult(default(TValue)!);
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            InvokeAsync<TValue>(identifier, args);

        public IEnumerable<string> Identifiers => Calls.Select(c => c.Identifier);

        public object?[] Last(string identifier) => Calls.Last(c => string.Equals(c.Identifier, identifier, StringComparison.Ordinal)).Args;
    }

    private sealed class RecordingLogger : ILogger<MapInteropService>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            Entries.Add((logLevel, formatter(state, exception)));
        }
    }

    private static MapInteropService Sut(
        RecordingJsRuntime js, IAssetProvider? repo = null, MapRenderMode mode = MapRenderMode.Leaflet, ApiScopeRoutes? routes = null,
        IEnumerable<string>? iconOrigins = null, IProviderPool? pool = null, ILogger<MapInteropService>? logger = null)
    {
        var mapLibre = new MapLibreOptions();
        foreach (var origin in iconOrigins ?? []) mapLibre.IconOrigins.Add(origin);
        return new MapInteropService(js, repo ?? new TestAssetProvider(),
            Options.Create(new MapInteropOptions { RenderMode = mode, MapLibre = mapLibre }), new FakeTimeProvider(), routes, logger, pool);
    }

    private static ApiScopeRoutes Routes() => new(Gateway, "api://kernel/access_as_user");

    private static string? Json(object? value) => value is null ? null : JsonSerializer.Serialize(value);

    private static AssetType PointType(MarkerShape? shape = null, string icon = "") =>
        new() { Id = Guid.NewGuid(), Name = "Poste", Color = "#aa0000", AllowedGeometryType = GeometryType.Point, MarkerShape = shape, IconUrl = icon };

    private static TestAssetProvider Repo(params AssetType[] types)
    {
        var repo = new TestAssetProvider();
        foreach (var type in types) repo.AddAssetType(type);
        return repo;
    }

    private static GeoFeature Feature(AssetType type, string id = "f1") => new() { Id = id, Properties = { AssetTypeId = type.Id.ToString() } };

    // ── Leaflet initializeMap ───────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(MapRenderMode.Leaflet)]
    [InlineData(MapRenderMode.Canvas)]
    [InlineData(MapRenderMode.WebGL)]
    public async Task Leaflet_WithoutAGatewayOrIconOrigins_InitializesExactlyAsBefore(MapRenderMode mode)
    {
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, mode: mode);

        await sut.InitializeMapAsync(Div, -12.9, -38.5, 13);

        js.Last("GeoAssets.initializeMap").Should().Equal(Div, -12.9, -38.5, 13, mode.ToString().ToUpperInvariant());
    }

    [Fact]
    public async Task Leaflet_WithOnlyInvalidIconOrigins_InitializesExactlyAsBefore()
    {
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, iconOrigins: ["https://*.example.test", "not an origin"]);

        await sut.InitializeMapAsync(Div, 0, 0, 3);

        js.Last("GeoAssets.initializeMap").Should().HaveCount(5);
    }

    [Fact]
    public async Task Leaflet_WithTheGateway_PassesItsBaseUrl_AndNoIconOrigins()
    {
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, routes: Routes());

        await sut.InitializeMapAsync(Div, 0, 0, 3);

        var args = js.Last("GeoAssets.initializeMap");
        args.Should().HaveCount(6);
        Json(args[5]).Should().Be("""{"gatewayBaseUrl":"https://gw.example.test/","iconOrigins":null}""");
    }

    [Fact]
    public async Task Leaflet_WithIconOrigins_PassesThemNormalized_InOrder_OnceEach()
    {
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, iconOrigins: ["https://Icons.example.test/, https://cdn.example.test:8443", "https://icons.example.test"]);

        await sut.InitializeMapAsync(Div, 0, 0, 3);

        Json(js.Last("GeoAssets.initializeMap")[5])
            .Should().Be("""{"gatewayBaseUrl":null,"iconOrigins":["https://icons.example.test","https://cdn.example.test:8443"]}""");
    }

    [Fact]
    public async Task AnInvalidIconOrigin_IsLoggedOnce_AsAWarning()
    {
        var logger = new RecordingLogger();

        await using var sut = Sut(new RecordingJsRuntime(), iconOrigins: ["https://ok.example.test https://bad.example.test/path"], logger: logger);

        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning)
            .Which.Message.Should().Contain("https://bad.example.test/path").And.Contain("IconOrigins");
    }

    // ── MapLibre options ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task MapLibre_TheMapOptions_CarryTheNormalizedIconOrigins()
    {
        await using var sut = Sut(new RecordingJsRuntime(), mode: MapRenderMode.MapLibre, iconOrigins: ["https://ICONS.example.test:443/", "bad"]);

        sut.MapLibreMap!.IconOrigins.Should().Equal("https://icons.example.test");
    }

    [Fact]
    public async Task MapLibre_WithoutIconOrigins_TheMapOptionsCarryNone()
    {
        await using var sut = Sut(new RecordingJsRuntime(), mode: MapRenderMode.MapLibre);

        sut.MapLibreMap!.IconOrigins.Should().BeNull();
    }

    // ── Features of a type with its own marker (Leaflet and overlay) ─────────────────────────────────────────

    [Fact]
    public async Task ACircleType_WithoutLayers_RendersItsFeatureUnstyled_AsBefore()
    {
        var type = PointType();
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, Repo(type));

        await sut.RenderFeatureAsync(Div, Feature(type));

        js.Last("GeoAssets.renderFeature")[3].Should().BeNull();
    }

    [Fact]
    public async Task ATypeWithItsOwnShape_WithoutLayers_StylesItsFeature_WithThatShape()
    {
        var type = PointType(MarkerShape.Triangle);
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, Repo(type));

        await sut.RenderFeatureAsync(Div, Feature(type));

        ((LayerStyleOptions)js.Last("GeoAssets.renderFeature")[3]!).MarkerShape.Should().Be(MarkerShape.Triangle);
    }

    [Fact]
    public async Task TheRawJsonPath_StylesAShapedTypesFeatures_EvenWithoutLayers()
    {
        var shaped = PointType(MarkerShape.Star);
        var plain = PointType();
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, Repo(shaped, plain));
        var raw = $$$"""
            [{"type":"Feature","id":"a","properties":{"assetTypeId":"{{{shaped.Id}}}"},"geometry":{"type":"Point","coordinates":[0,0]}},
             {"type":"Feature","id":"b","properties":{"assetTypeId":"{{{plain.Id}}}"},"geometry":{"type":"Point","coordinates":[1,1]}}]
            """;

        await sut.RenderAllFeaturesRawJsonAsync(Div, raw);

        var styles = (Dictionary<string, LayerStyleOptions>)js.Last("GeoAssets.renderFeatureBatch")[3]!;
        styles.Keys.Should().Equal("a");
        styles["a"].MarkerShape.Should().Be(MarkerShape.Star);
    }

    [Fact]
    public async Task TheRawJsonPath_NoLayerNoScopeNoMarker_SendsNoStyles_AsBefore()
    {
        var plain = PointType();
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, Repo(plain));
        var raw = $$$"""[{"type":"Feature","id":"b","properties":{"assetTypeId":"{{{plain.Id}}}"},"geometry":{"type":"Point","coordinates":[1,1]}}]""";

        await sut.RenderAllFeaturesRawJsonAsync(Div, raw);

        js.Last("GeoAssets.renderFeatureBatch")[3].Should().BeNull();
    }

    // ── MapLibre tile markers ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task MapLibre_ShowingTheKernelsTiles_WithAllCircles_SendsNoScope()
    {
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, Repo(PointType()), MapRenderMode.MapLibre);

        await sut.ShowTileLayersAsync(Div);

        js.Identifiers.Should().Equal("import", "GeoAssetsMapLibre.showTileLayers");
    }

    [Fact]
    public async Task MapLibre_ShowingTheKernelsTiles_WithAShapedType_FollowsWithItsMarkers()
    {
        var poste = PointType(MarkerShape.Triangle);
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, Repo(poste, PointType()), MapRenderMode.MapLibre);

        await sut.ShowTileLayersAsync(Div);

        js.Identifiers.Should().Equal("import", "GeoAssetsMapLibre.showTileLayers", "GeoAssetsMapLibre.applyProjectLayerScope");
        var args = js.Last("GeoAssetsMapLibre.applyProjectLayerScope");
        args[0].Should().Be(Div);
        var set = ((MapLibreLayerScope)args[1]!).TileSets.Should().ContainSingle().Subject;
        set.TenantDomain.Should().BeEmpty();
        set.Markers.Should().ContainSingle().Which.Type.Should().Be(new MapLibreMarker("triangle", null));
    }

    [Fact]
    public async Task MapLibre_AShapedLayer_SendsEveryTypeOfItsProvider_ThatMayHoldPoints()
    {
        var star = new Layer { Id = Guid.NewGuid(), GeometryType = GeometryType.Point, MarkerShape = MarkerShape.Star };
        var poste = PointType();
        var cable = new AssetType { Id = Guid.NewGuid(), Name = "Cable", AllowedGeometryType = GeometryType.LineString };
        var repo = Repo(poste, cable);
        repo.AddLayer(star);
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, repo, MapRenderMode.MapLibre);

        await sut.ShowTileLayersAsync(Div);

        var markers = ((MapLibreLayerScope)js.Last("GeoAssetsMapLibre.applyProjectLayerScope")[1]!).TileSets.Single().Markers;
        markers.Select(m => m.AssetTypeId).Should().Contain(poste.Id.ToString("D")).And.NotContain(cable.Id.ToString("D"));
        markers.Single(m => string.Equals(m.AssetTypeId, poste.Id.ToString("D"), StringComparison.Ordinal)).Layers.Should().ContainSingle(l => l.Marker.Shape == "star");
    }

    [Fact]
    public async Task MapLibre_ShowingTheTiles_KeepsTheMapsScope_InTheMarkersPayload()
    {
        var poste = PointType(MarkerShape.Triangle);
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, Repo(poste), MapRenderMode.MapLibre);
        await sut.ApplyProjectLayerScopeAsync(Div, new ProjectLayerScope
        {
            Overrides = [new ProjectLayerOverride { LayerId = poste.Id, Visible = true, Style = new ProjectStyleOverride { MarkerShape = MarkerShape.Star } }],
        });

        await sut.ShowTileLayersAsync(Div);

        var set = ((MapLibreLayerScope)js.Last("GeoAssetsMapLibre.applyProjectLayerScope")[1]!).TileSets.Single();
        set.Layers.Should().ContainSingle().Which.Style!.MarkerShape.Should().Be(MarkerShape.Star);
        set.Markers.Should().ContainSingle();
    }

    [Fact]
    public async Task MapLibre_ApplyingAScope_CarriesTheCatalogsMarkers()
    {
        var poste = PointType(MarkerShape.Diamond);
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, Repo(poste), MapRenderMode.MapLibre);

        await sut.ApplyProjectLayerScopeAsync(Div, null);

        var payload = (MapLibreLayerScope)js.Last("GeoAssetsMapLibre.applyProjectLayerScope")[1]!;
        payload.TileSets.Single().Markers.Single().Type.Shape.Should().Be("diamond", "the markers need no scope");
    }

    [Fact]
    public async Task MapLibre_ASilosShapedTypes_AreSentUnderItsTileSet_WhenItsTilesAreShown()
    {
        var siloInner = Repo(PointType(MarkerShape.Star));
        var pool = new ProviderPool();
        pool.Add("silo", MapInteropServiceLayerScopeTests.SiloProviderProxy.Over(siloInner, "coelba.local"));
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, new TestAssetProvider(), MapRenderMode.MapLibre, Routes(), pool: pool);

        await sut.ShowTileLayersAsync(Div, "coelba.local", editable: false);

        js.Identifiers.Should().Equal("import", "GeoAssetsMapLibre.showTileLayers", "GeoAssetsMapLibre.applyProjectLayerScope");
        var set = ((MapLibreLayerScope)js.Last("GeoAssetsMapLibre.applyProjectLayerScope")[1]!).TileSets.Single();
        set.TenantDomain.Should().Be("coelba.local");
        set.Markers.Single().Type.Shape.Should().Be("star");
    }

    [Fact]
    public async Task Leaflet_ShowingTheTiles_NeverSendsMarkers()
    {
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, Repo(PointType(MarkerShape.Triangle)), routes: Routes());

        await sut.ShowTileLayersAsync(Div);

        js.Identifiers.Should().NotContain(i => i.EndsWith("applyProjectLayerScope", StringComparison.Ordinal));
    }
}
