using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Identity.Authentication;
using GeoAssets.Shared.Interfaces;
using GeoAssets.Shared.Services;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.JSInterop;
using Xunit;

namespace GeoAssets.Shared.Tests.Services;

/// <summary>
/// XD01-436 — <see cref="MapInteropService"/> as <see cref="IMapTileLayerInterop"/>: the tile layer calls reach the render
/// mode's namespace with the style under the gateway, a Leaflet map follows <c>{v}</c> only while its tile layer is shown,
/// and every re-read raises <see cref="IMapTileLayerInterop.TileStyleRefreshed"/> with the <c>{v}</c> it answered and
/// when it started.
/// </summary>
public sealed class MapInteropServiceTileLayerTests
{
    private const string Div = "map1";
    private const string StyleUrl = "https://gw.example/tiles/style.json";

    private sealed class RecordingJsRuntime : IJSRuntime
    {
        public List<(string Identifier, object?[] Args)> Calls { get; } = [];
        public Dictionary<string, object?> Results { get; } = new(StringComparer.Ordinal);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            Calls.Add((identifier, args ?? []));
            return ValueTask.FromResult(Results.TryGetValue(identifier, out var r) && r is TValue value ? value : default!);
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            InvokeAsync<TValue>(identifier, args);

        public IEnumerable<string> Identifiers => Calls.Select(c => c.Identifier);
    }

    private static MapInteropService Sut(RecordingJsRuntime js, TestAssetProvider repo, MapRenderMode mode, FakeTimeProvider time) =>
        new(js, repo,
            Options.Create(new MapInteropOptions
            {
                RenderMode = mode,
                LeafletTileSplit = true,
                MapLibre = new MapLibreOptions { StyleRefreshInterval = TimeSpan.Zero, WriteRefreshDelay = TimeSpan.FromSeconds(1) }
            }),
            time, new ApiScopeRoutes(new Uri("https://gw.example/"), "api://kernel/access_as_user"));

    [Fact]
    public async Task MapLibre_shows_hides_and_hides_tile_copies_through_its_namespace()
    {
        var info = new MapTileStyleInfo("abc-e1-0.1", null, null, 15);
        var js = new RecordingJsRuntime();
        js.Results["GeoAssetsMapLibre.showTileLayers"] = info;
        await using var sut = Sut(js, new TestAssetProvider(), MapRenderMode.MapLibre, new FakeTimeProvider());

        var shown = await sut.ShowTileLayersAsync(Div);
        await sut.SetHiddenTileFeaturesAsync(Div, ["a", "b"]);
        await sut.HideTileLayersAsync(Div);

        shown.Should().Be(info);
        sut.TileStyleUrl.Should().Be(StyleUrl);
        js.Identifiers.Should().Equal("import", "GeoAssetsMapLibre.showTileLayers", "GeoAssetsMapLibre.setHiddenTileFeatures", "GeoAssetsMapLibre.hideTileLayers");
        js.Calls[1].Args.Should().Equal(Div, StyleUrl);
        js.Calls[2].Args[1].Should().BeEquivalentTo(new[] { "a", "b" });
    }

    [Fact]
    public async Task MapLibre_raises_the_v_of_each_re_read_with_when_it_started()
    {
        var js = new RecordingJsRuntime();
        js.Results["GeoAssetsMapLibre.refreshTileStyle"] = "abc-e1-0.2";
        var repo = new TestAssetProvider();
        var time = new FakeTimeProvider();
        await using var sut = Sut(js, repo, MapRenderMode.MapLibre, time);
        var raised = new List<MapTileStyleRefreshedEventArgs>();
        sut.TileStyleRefreshed += (_, e) => raised.Add(e);
        await sut.InitializeMapAsync(Div, 0, 0, 3);

        repo.Add(new GeoFeature { Id = "f1" });
        time.Advance(TimeSpan.FromSeconds(1));

        raised.Should().ContainSingle();
        raised[0].DivId.Should().Be(Div);
        raised[0].Version.Should().Be("abc-e1-0.2");
        raised[0].StartedAt.Should().Be(time.GetUtcNow());
    }

    [Fact]
    public async Task Leaflet_follows_v_only_while_its_tile_layer_is_shown()
    {
        var js = new RecordingJsRuntime();
        js.Results["GeoAssets.refreshTileStyle"] = "abc-e1-0.2";
        var repo = new TestAssetProvider();
        var time = new FakeTimeProvider();
        await using var sut = Sut(js, repo, MapRenderMode.Canvas, time);
        var raised = new List<MapTileStyleRefreshedEventArgs>();
        sut.TileStyleRefreshed += (_, e) => raised.Add(e);
        await sut.InitializeMapAsync(Div, 0, 0, 3);

        repo.Add(new GeoFeature { Id = "before-the-tiles" });
        time.Advance(TimeSpan.FromSeconds(1));
        js.Identifiers.Should().NotContain("GeoAssets.refreshTileStyle", "a Leaflet map without its tile layer re-reads nothing");

        await sut.ShowTileLayersAsync(Div);
        await sut.SetHiddenTileFeaturesAsync(Div, ["a"]);
        repo.Add(new GeoFeature { Id = "f1" });
        time.Advance(TimeSpan.FromSeconds(1));

        await sut.HideTileLayersAsync(Div);
        repo.Add(new GeoFeature { Id = "f2" });
        time.Advance(TimeSpan.FromSeconds(1));

        js.Identifiers.Should().Equal(
            "GeoAssets.initializeMap", "GeoAssets.showTileLayers", "GeoAssets.refreshTileStyle", "GeoAssets.hideTileLayers");
        js.Calls[1].Args.Should().Equal(Div, StyleUrl);
        raised.Should().ContainSingle().Which.Version.Should().Be("abc-e1-0.2");
        js.Identifiers.Should().NotContain(i => i.StartsWith("GeoAssetsMapLibre", StringComparison.Ordinal));
    }

    // ── A distributor silo's tiles (XD01-484) ─────────────────────────────────

    private const string SiloStyleUrl = "https://gw.example/silos/coelba.local/tiles/style.json";

    [Fact]
    public async Task MapLibre_shows_filters_and_hides_a_silos_tiles_from_its_style_under_the_gateway()
    {
        var info = new MapTileStyleInfo("coelba-e7-0.1", 0, 11, 15);
        var js = new RecordingJsRuntime();
        js.Results["GeoAssetsMapLibre.showTileLayers"] = info;
        await using var sut = Sut(js, new TestAssetProvider(), MapRenderMode.MapLibre, new FakeTimeProvider());

        var shown = await sut.ShowTileLayersAsync(Div, "coelba.local");
        await sut.SetHiddenTileFeaturesAsync(Div, ["c"], "coelba.local");
        await sut.HideTileLayersAsync(Div, "coelba.local");

        shown.Should().Be(info);
        sut.SiloTileStyleUrl("coelba.local").Should().Be(new Uri(SiloStyleUrl));
        js.Identifiers.Should().Equal("import", "GeoAssetsMapLibre.showTileLayers", "GeoAssetsMapLibre.setHiddenTileFeatures", "GeoAssetsMapLibre.hideTileLayers");
        js.Calls[1].Args.Should().Equal(Div, SiloStyleUrl, "coelba.local", true);
        js.Calls[2].Args[2].Should().Be("coelba.local");
        js.Calls[3].Args.Should().Equal(Div, "coelba.local");
    }

    [Theory]
    [InlineData("coelba local")]
    [InlineData("../tiles")]
    [InlineData("coelba.local/x")]
    public async Task A_domain_that_is_not_a_host_name_shows_nothing_and_calls_no_JS(string tenantDomain)
    {
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, new TestAssetProvider(), MapRenderMode.MapLibre, new FakeTimeProvider());

        var shown = await sut.ShowTileLayersAsync(Div, tenantDomain);

        shown.Should().BeNull();
        sut.SiloTileStyleUrl(tenantDomain).Should().BeNull();
        js.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Without_a_gateway_a_silo_shows_nothing()
    {
        var js = new RecordingJsRuntime();
        await using var sut = new MapInteropService(js, new TestAssetProvider(),
            Options.Create(new MapInteropOptions { RenderMode = MapRenderMode.MapLibre }), new FakeTimeProvider());

        (await sut.ShowTileLayersAsync(Div, "coelba.local")).Should().BeNull();
        js.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Each_silo_is_re_read_on_its_own_timer_while_shown_and_never_after_this_clients_writes()
    {
        var js = new RecordingJsRuntime();
        js.Results["GeoAssetsMapLibre.refreshTileStyle"] = "v2";
        var repo = new TestAssetProvider();
        var time = new FakeTimeProvider();
        await using var sut = new MapInteropService(js, repo,
            Options.Create(new MapInteropOptions
            {
                RenderMode = MapRenderMode.MapLibre,
                MapLibre = new MapLibreOptions { StyleRefreshInterval = TimeSpan.FromMinutes(1), WriteRefreshDelay = TimeSpan.FromSeconds(1) }
            }),
            time, new ApiScopeRoutes(new Uri("https://gw.example/"), "api://kernel/access_as_user"));
        var raised = new List<MapTileStyleRefreshedEventArgs>();
        sut.TileStyleRefreshed += (_, e) => raised.Add(e);
        await sut.InitializeMapAsync(Div, 0, 0, 3);
        await sut.ShowTileLayersAsync(Div, "coelba.local");
        await sut.ShowTileLayersAsync(Div, "cemar.local");

        repo.Add(new GeoFeature { Id = "f1" });
        time.Advance(TimeSpan.FromSeconds(1));
        raised.Select(e => e.TenantDomain).Should().Equal([null], "a write moves the kernel's {v} only");

        raised.Clear();
        await sut.HideTileLayersAsync(Div, "cemar.local");
        time.Advance(TimeSpan.FromMinutes(1));

        raised.Select(e => e.TenantDomain).Should().BeEquivalentTo(new string?[] { null, "coelba.local" },
            "the kernel and the shown silo are re-read, the hidden one no more");
        js.Calls.Where(c => string.Equals(c.Identifier, "GeoAssetsMapLibre.refreshTileStyle", StringComparison.Ordinal) && c.Args.Length == 2)
            .Select(c => c.Args[1]).Should().Equal("coelba.local");
    }

    [Theory]
    [InlineData(MapRenderMode.Leaflet)]
    [InlineData(MapRenderMode.Canvas)]
    public async Task Leaflet_draws_no_silo_tiles_calls_no_JS_and_re_reads_no_silo_style(MapRenderMode mode)
    {
        var js = new RecordingJsRuntime();
        var time = new FakeTimeProvider();
        await using var sut = new MapInteropService(js, new TestAssetProvider(),
            Options.Create(new MapInteropOptions
            {
                RenderMode = mode,
                LeafletTileSplit = true,
                MapLibre = new MapLibreOptions { StyleRefreshInterval = TimeSpan.FromMinutes(1) }
            }),
            time, new ApiScopeRoutes(new Uri("https://gw.example/"), "api://kernel/access_as_user"));
        var raised = new List<MapTileStyleRefreshedEventArgs>();
        sut.TileStyleRefreshed += (_, e) => raised.Add(e);

        var shown = await sut.ShowTileLayersAsync(Div, "coelba.local");
        await sut.SetHiddenTileFeaturesAsync(Div, ["c"], "coelba.local");
        await sut.HideTileLayersAsync(Div, "coelba.local");
        time.Advance(TimeSpan.FromMinutes(2));

        shown.Should().BeNull("a silo is drawn from its tiles in MapLibre only (XD01-485)");
        js.Calls.Should().BeEmpty();
        raised.Should().BeEmpty();
    }

    [Fact]
    public async Task Leaflet_split_still_shows_the_kernels_tiles_through_the_tenant_overload()
    {
        var info = new MapTileStyleInfo("abc-e1-0.1", 0, 13, 9);
        var js = new RecordingJsRuntime();
        js.Results["GeoAssets.showTileLayers"] = info;
        await using var sut = Sut(js, new TestAssetProvider(), MapRenderMode.Canvas, new FakeTimeProvider());

        var shown = await sut.ShowTileLayersAsync(Div, (string?)null);

        shown.Should().Be(info);
        js.Identifiers.Should().Equal("GeoAssets.showTileLayers");
        js.Calls[0].Args.Should().Equal(Div, StyleUrl);
    }

    // ── Editing a silo's features (XD01-495) ──────────────────────────────────

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task MapLibre_shows_a_silos_tiles_read_only_unless_its_entry_may_edit(bool editable, bool readOnly)
    {
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, new TestAssetProvider(), MapRenderMode.MapLibre, new FakeTimeProvider());

        await sut.ShowTileLayersAsync(Div, "coelba.local", editable);

        js.Calls[1].Identifier.Should().Be("GeoAssetsMapLibre.showTileLayers");
        js.Calls[1].Args.Should().Equal(Div, SiloStyleUrl, "coelba.local", readOnly);
    }

    [Fact]
    public async Task The_two_argument_silo_show_keeps_its_tiles_read_only()
    {
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, new TestAssetProvider(), MapRenderMode.MapLibre, new FakeTimeProvider());

        await sut.ShowTileLayersAsync(Div, "coelba.local");

        js.Calls.Where(c => string.Equals(c.Identifier, "GeoAssetsMapLibre.showTileLayers", StringComparison.Ordinal))
            .Should().ContainSingle().Which.Args.Should().Equal(Div, SiloStyleUrl, "coelba.local", true);
    }

    [Fact]
    public async Task The_three_argument_show_of_the_kernel_is_its_own_show()
    {
        var js = new RecordingJsRuntime();
        await using var sut = Sut(js, new TestAssetProvider(), MapRenderMode.MapLibre, new FakeTimeProvider());

        await sut.ShowTileLayersAsync(Div, null, editable: true);

        js.Calls[1].Args.Should().Equal(Div, StyleUrl);
    }

    [Theory]
    [InlineData(MapRenderMode.Leaflet)]
    [InlineData(MapRenderMode.Canvas)]
    public async Task Leaflet_shows_no_silo_tiles_even_editable_and_calls_no_JS(MapRenderMode mode)
    {
        var js = new RecordingJsRuntime();
        var time = new FakeTimeProvider();
        await using var sut = Sut(js, new TestAssetProvider(), mode, time);

        var shown = await sut.ShowTileLayersAsync(Div, "coelba.local", editable: true);
        sut.NotifyTileWrite("coelba.local");
        time.Advance(TimeSpan.FromSeconds(5));

        shown.Should().BeNull();
        js.Calls.Should().BeEmpty();
    }

    private static IEnumerable<(string Identifier, object?[] Args)> Refreshes(RecordingJsRuntime js) =>
        js.Calls.Where(c => string.Equals(c.Identifier, "GeoAssetsMapLibre.refreshTileStyle", StringComparison.Ordinal));

    [Fact]
    public async Task A_silo_write_re_reads_that_silos_style_after_the_write_delay_and_nothing_else()
    {
        var js = new RecordingJsRuntime();
        js.Results["GeoAssetsMapLibre.refreshTileStyle"] = "coelba-e7-0.2";
        var time = new FakeTimeProvider();
        await using var sut = Sut(js, new TestAssetProvider(), MapRenderMode.MapLibre, time);
        var raised = new List<MapTileStyleRefreshedEventArgs>();
        sut.TileStyleRefreshed += (_, e) => raised.Add(e);
        await sut.InitializeMapAsync(Div, 0, 0, 3);
        await sut.ShowTileLayersAsync(Div, "coelba.local", editable: true);
        await sut.ShowTileLayersAsync(Div, "cemar.local", editable: true);

        sut.NotifyTileWrite("coelba.local");
        time.Advance(TimeSpan.FromMilliseconds(999));
        Refreshes(js).Should().BeEmpty("the re-read waits WriteRefreshDelay for the server to commit");

        time.Advance(TimeSpan.FromMilliseconds(1));

        Refreshes(js).Select(c => c.Args).Should().ContainSingle().Which.Should().Equal(Div, "coelba.local");
        raised.Should().ContainSingle().Which.TenantDomain.Should().Be("coelba.local");
        raised[0].Version.Should().Be("coelba-e7-0.2");

        time.Advance(TimeSpan.FromMinutes(5));
        Refreshes(js).Should().ContainSingle("one write is one re-read");
    }

    [Fact]
    public async Task A_burst_of_silo_writes_is_one_re_read_and_the_domain_matches_ignoring_case()
    {
        var js = new RecordingJsRuntime();
        var time = new FakeTimeProvider();
        await using var sut = Sut(js, new TestAssetProvider(), MapRenderMode.MapLibre, time);
        await sut.InitializeMapAsync(Div, 0, 0, 3);
        await sut.ShowTileLayersAsync(Div, "coelba.local", editable: true);

        sut.NotifyTileWrite("coelba.local");
        time.Advance(TimeSpan.FromMilliseconds(500));
        sut.NotifyTileWrite("COELBA.local");
        time.Advance(TimeSpan.FromMilliseconds(999));
        Refreshes(js).Should().BeEmpty();
        time.Advance(TimeSpan.FromMilliseconds(1));

        Refreshes(js).Should().ContainSingle().Which.Args.Should().Equal(Div, "coelba.local");
    }

    [Fact]
    public async Task A_kernel_write_notice_re_reads_the_kernels_style_only()
    {
        var js = new RecordingJsRuntime();
        var time = new FakeTimeProvider();
        await using var sut = Sut(js, new TestAssetProvider(), MapRenderMode.MapLibre, time);
        var raised = new List<MapTileStyleRefreshedEventArgs>();
        sut.TileStyleRefreshed += (_, e) => raised.Add(e);
        await sut.InitializeMapAsync(Div, 0, 0, 3);
        await sut.ShowTileLayersAsync(Div, "coelba.local", editable: true);

        sut.NotifyTileWrite(null);
        time.Advance(TimeSpan.FromSeconds(1));

        Refreshes(js).Should().ContainSingle().Which.Args.Should().Equal(Div);
        raised.Should().ContainSingle().Which.TenantDomain.Should().BeNull();
    }

    [Fact]
    public async Task A_write_notice_for_a_silo_never_shown_or_already_hidden_re_reads_nothing()
    {
        var js = new RecordingJsRuntime();
        var time = new FakeTimeProvider();
        await using var sut = Sut(js, new TestAssetProvider(), MapRenderMode.MapLibre, time);
        var raised = new List<MapTileStyleRefreshedEventArgs>();
        sut.TileStyleRefreshed += (_, e) => raised.Add(e);
        await sut.InitializeMapAsync(Div, 0, 0, 3);
        await sut.ShowTileLayersAsync(Div, "coelba.local", editable: true);
        await sut.HideTileLayersAsync(Div, "coelba.local");

        sut.NotifyTileWrite("cemar.local");
        sut.NotifyTileWrite("coelba.local");
        time.Advance(TimeSpan.FromMinutes(1));

        Refreshes(js).Should().BeEmpty();
        raised.Should().BeEmpty();
    }

    [Fact]
    public async Task A_write_notice_before_any_map_or_show_does_nothing()
    {
        var js = new RecordingJsRuntime();
        var time = new FakeTimeProvider();
        await using var sut = Sut(js, new TestAssetProvider(), MapRenderMode.MapLibre, time);

        sut.NotifyTileWrite(null);
        sut.NotifyTileWrite("coelba.local");
        time.Advance(TimeSpan.FromMinutes(1));

        js.Calls.Should().BeEmpty();
    }
}
