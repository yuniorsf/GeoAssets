using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Providers;
using GeoAssets.Core.Rendering;
using GeoAssets.Core.Services;
using GeoAssets.Identity.Authentication;
using GeoAssets.Shared.Interfaces;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.Rendering;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.Rendering;

/// <summary>
/// XD01-484 — <see cref="HybridLodMapLayerRenderer"/> with distributor silo entries: it takes a REST entry naming a silo
/// (<see cref="IRemoteAssetProvider.TenantDomain"/>) on the gateway's origin, draws it from that silo's own style
/// (<c>{gateway}/silos/{tenantDomain}/tiles/style.json</c>), and keeps every style on the map apart — the kernel's and
/// each silo's tiles, <c>{v}</c>, overlay and hidden tile copies — so they coexist and are refreshed and removed on their
/// own. The kernel's calls are the ones it made before. In the Leaflet modes a silo entry is declined whatever
/// <see cref="MapInteropOptions.LeafletTileSplit"/> says (XD01-489) — its style is never read — so
/// <see cref="VectorFeatureMapLayerRenderer"/> draws its bounded <c>features/bounds</c> page.
/// </summary>
public sealed class HybridLodMapLayerRendererSiloTests
{
    private const string Div = "geoassets-map";
    private const string Coelba = "coelba.local";
    private const string Cemar = "cemar.local";
    private static readonly Uri Gateway = new("https://gw.example/");

    private readonly LayerRecordingMapInterop _map = new();
    private readonly FakeTileLayerInterop _tiles;
    private readonly FeatureSelectionState _selection = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
    private readonly Dictionary<IAssetProvider, ProviderEntry> _entries = [];

    public HybridLodMapLayerRendererSiloTests() => _tiles = new FakeTileLayerInterop(_map);

    private HybridLodMapLayerRenderer Renderer(
        MapRenderMode mode = MapRenderMode.MapLibre, bool split = false, bool withGateway = true, string? styleUrl = null) =>
        new(_map, new FeatureRenderPipeline(),
            Options.Create(new MapInteropOptions
            {
                RenderMode = mode,
                LeafletTileSplit = split,
                MapLibre = new MapLibreOptions { StyleUrl = styleUrl ?? MapLibreOptions.DefaultStyleUrl }
            }),
            _tiles, _selection,
            withGateway ? new ApiScopeRoutes(Gateway, "api://kernel/access_as_user") : null,
            _time);

    private static KernelLayerProvider Silo(string domain, string? baseAddress = "https://gw.example/api/geoassets/") =>
        new(RestCapabilities.Silo, baseAddress, domain);

    private static GeoFeature Pole(string id) =>
        new() { Id = id, Geometry = new GeoPoint(-38.5, -12.9), Properties = new GeoFeatureProperties { Name = id } };

    private MapLayerRenderRequest Request(IAssetProvider provider)
    {
        if (!_entries.TryGetValue(provider, out var entry))
            _entries[provider] = entry = new ProviderEntry { Name = "Entry", Provider = provider };
        return MapLayerRenderRequest.For(Div, entry);
    }

    private static class RestCapabilities
    {
        public const ProviderRenderCapabilities Silo =
            KernelLayerProvider.Kernel & ~(ProviderRenderCapabilities.InteractiveEditing | ProviderRenderCapabilities.VectorImport);
    }

    // ── Which entries, which style ────────────────────────────────────────────

    [Fact]
    public void Takes_a_silo_entry_on_the_gateway_also_through_the_decorator_chain()
    {
        var renderer = Renderer();

        renderer.CanRender(Silo(Coelba)).Should().BeTrue();
        renderer.CanRender(new ValidatingAssetProvider(Silo(Coelba))).Should().BeTrue();
        HybridLodMapLayerRenderer.TenantDomainOf(new ValidatingAssetProvider(Silo(Coelba))).Should().Be(Coelba);
        HybridLodMapLayerRenderer.TenantDomainOf(new KernelLayerProvider()).Should().BeNull();
    }

    [Fact]
    public void Declines_a_silo_entry_on_another_origin_with_an_invalid_domain_or_without_a_gateway()
    {
        Renderer().CanRender(Silo(Coelba, "https://elsewhere.example/api/geoassets/")).Should().BeFalse();
        Renderer().CanRender(Silo("coelba local")).Should().BeFalse("a domain that is not a host name names no silo path");
        Renderer(withGateway: false, styleUrl: "https://gw.example/tiles/style.json").CanRender(Silo(Coelba))
            .Should().BeFalse("a silo's tiles are only ever addressed on the gateway");
        Renderer(withGateway: false, styleUrl: "https://gw.example/tiles/style.json").CanRender(new KernelLayerProvider())
            .Should().BeTrue("the kernel's entry is taken as before");
        Renderer(MapRenderMode.Canvas).CanRender(Silo(Coelba)).Should().BeFalse();
        Renderer(MapRenderMode.Canvas, split: true).CanRender(Silo(Coelba))
            .Should().BeFalse("a silo is drawn from its tiles in MapLibre only (XD01-485)");
    }

    [Theory]
    [InlineData(MapRenderMode.Leaflet, false)]
    [InlineData(MapRenderMode.Leaflet, true)]
    [InlineData(MapRenderMode.Canvas, false)]
    [InlineData(MapRenderMode.Canvas, true)]
    public void Declines_a_silo_entry_in_every_Leaflet_mode_even_with_the_tile_split(MapRenderMode mode, bool split)
    {
        using var renderer = Renderer(mode, split);

        renderer.CanRender(Silo(Coelba)).Should().BeFalse();
        renderer.CanRender(new ValidatingAssetProvider(Silo(Coelba))).Should().BeFalse();
        renderer.CanRender(new KernelLayerProvider()).Should().Be(split, "the kernel's entry is taken with the tile split only");
    }

    [Fact]
    public void Leaflet_split_never_reads_a_silos_style()
    {
        _tiles.SiloInfo[Coelba] = new MapTileStyleInfo("coelba-e7-0.1", 0, 11, 9);
        using var renderer = Renderer(MapRenderMode.Leaflet, split: true);

        renderer.CanRender(Silo(Coelba)).Should().BeFalse();

        _map.Calls.Should().NotContain(c => c.Contains("@" + Coelba, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null, "https://gw.example/silos/coelba.local/tiles/style.json")]
    [InlineData("tiles/style.json?layers=network", "https://gw.example/silos/coelba.local/tiles/style.json?layers=network")]
    [InlineData("/tiles/style.json", "https://gw.example/silos/coelba.local/tiles/style.json")]
    [InlineData("https://gw.example/tiles/style.json?layers=a", "https://gw.example/silos/coelba.local/tiles/style.json?layers=a")]
    [InlineData("https://cdn.example/tiles/style.json", "https://gw.example/silos/coelba.local/tiles/style.json")]
    public void Derives_the_silo_style_under_the_gateway(string? styleUrl, string expected)
    {
        Renderer(styleUrl: styleUrl).SiloStyleUrl(Coelba).Should().Be(new Uri(expected));
        MapLibreOptions.ResolveSiloStyleUrl(styleUrl, Gateway, Coelba).Should().Be(expected);
    }

    [Fact]
    public void A_silo_style_needs_a_gateway_and_a_host_name()
    {
        MapLibreOptions.ResolveSiloStyleUrl(null, null, Coelba).Should().BeNull();
        MapLibreOptions.ResolveSiloStyleUrl(null, Gateway, null).Should().BeNull();
        MapLibreOptions.ResolveSiloStyleUrl(null, Gateway, "../kernel").Should().BeNull();
        MapLibreOptions.ResolveSiloStyleUrl(null, new Uri("https://gw.example/geo"), Coelba)
            .Should().Be("https://gw.example/geo/silos/coelba.local/tiles/style.json");
    }

    // ── The kernel and two silos ──────────────────────────────────────────────

    [Fact]
    public async Task The_kernel_and_two_silos_each_show_their_own_style()
    {
        var kernel = new KernelLayerProvider().With(Pole("k"));
        var coelba = Silo(Coelba).With(Pole("c"));
        var cemar = Silo(Cemar).With(Pole("m"));
        using var renderer = Renderer();

        await renderer.RenderAsync(Request(kernel));
        await renderer.RenderAsync(Request(coelba));
        await renderer.RenderAsync(Request(cemar));

        _map.Calls.Should().Equal(
            "show-tiles", "hidden:[]", "show-tiles@coelba.local", "hidden@coelba.local:[]", "show-tiles@cemar.local", "hidden@cemar.local:[]");
        kernel.GetAllCalls.Should().Be(0);
        coelba.GetAllCalls.Should().Be(0);
        cemar.GetAllCalls.Should().Be(0);
        coelba.BoundsReads.Should().Be(0);
    }

    [Fact]
    public async Task Selecting_a_silo_feature_hides_its_tile_copy_in_that_silos_tiles_only()
    {
        var kernel = new KernelLayerProvider().With(Pole("k"));
        var coelba = Silo(Coelba).With(Pole("c"));
        var cemar = Silo(Cemar).With(Pole("m"));
        using var renderer = Renderer();
        await renderer.RenderAsync(Request(kernel));
        await renderer.RenderAsync(Request(coelba));
        await renderer.RenderAsync(Request(cemar));
        _map.Calls.Clear();

        _selection.Select(coelba.GetById("c")!);

        _map.Calls.Should().Equal("render:c", "hidden@coelba.local:[c]");
        _tiles.SiloHidden[(Div, Coelba)].Should().Equal("c");
        _tiles.Hidden[Div].Should().BeEmpty("the kernel's tile copies are untouched");
        _tiles.SiloHidden[(Div, Cemar)].Should().BeEmpty();

        _map.Calls.Clear();
        _selection.Select(kernel.GetById("k")!);

        _map.Calls.Should().BeEquivalentTo("render:k", "hidden:[k]", "hidden@coelba.local:[]", "remove:c");
        _map.Calls.IndexOf("hidden@coelba.local:[]").Should().BeLessThan(_map.Calls.IndexOf("remove:c"),
            "a silo's tile copy shows again before its overlay goes");
    }

    [Fact]
    public async Task Each_style_follows_its_own_v_a_silos_refresh_does_not_release_the_kernels_write()
    {
        var kernel = new KernelLayerProvider().With(Pole("a"));
        var coelba = Silo(Coelba).With(Pole("c"));
        using var renderer = Renderer();
        await renderer.RenderAsync(Request(kernel));
        await renderer.RenderAsync(Request(coelba));
        _time.Advance(TimeSpan.FromMilliseconds(10));
        kernel.Update(Pole("a"));
        _map.Calls.Clear();

        _time.Advance(TimeSpan.FromSeconds(2));
        _tiles.Refreshed(Div, "coelba-e7-0.9", _time.GetUtcNow(), Coelba);
        _map.Calls.Should().BeEmpty("the silo's {v} says nothing about the kernel's tiles");

        _tiles.Refreshed(Div, "abc-e1-0.2", _time.GetUtcNow());
        _map.Calls.Should().Equal("hidden:[]", "remove:a");
    }

    // ── Removal ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Removing_a_silos_entry_takes_only_that_silos_tiles_and_overlay_off()
    {
        var kernel = new KernelLayerProvider().With(Pole("k"));
        var coelba = Silo(Coelba).With(Pole("c"));
        var cemar = Silo(Cemar).With(Pole("m"));
        using var renderer = Renderer();
        await renderer.RenderAsync(Request(kernel));
        await renderer.RenderAsync(Request(coelba));
        await renderer.RenderAsync(Request(cemar));
        _selection.Select(coelba.GetById("c")!);
        _map.Calls.Clear();

        await renderer.RemoveAsync(Request(coelba));

        _map.Calls.Should().Equal("hide-tiles@coelba.local", "remove:c");
        coelba.HasWriteSubscribers.Should().BeFalse();
        kernel.HasWriteSubscribers.Should().BeTrue();
        cemar.HasWriteSubscribers.Should().BeTrue();

        _map.Calls.Clear();
        await renderer.RenderViewportAsync(Request(cemar), new ViewportQuery(new BoundingBox(-38.6, -13.05, -38.4, -12.8), 16));
        _map.Calls.Should().NotContain(c => c.Contains("hide-tiles", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Two_entries_of_one_silo_share_its_tiles_until_the_last_goes()
    {
        var first = Silo(Coelba).With(Pole("c"));
        var second = Silo("COELBA.local").With(Pole("d"));
        using var renderer = Renderer();
        await renderer.RenderAsync(Request(first));
        await renderer.RenderAsync(Request(second));
        _map.Calls.Clear();

        await renderer.RemoveAsync(Request(first));
        _map.Calls.Should().BeEmpty("the silo's other entry still draws from its tiles");

        await renderer.RemoveAsync(Request(second));
        _map.Calls.Should().Equal("hide-tiles@COELBA.local");
    }

    [Fact]
    public async Task Removing_the_kernels_entry_leaves_the_silos_tiles()
    {
        var kernel = new KernelLayerProvider().With(Pole("k"));
        var coelba = Silo(Coelba).With(Pole("c"));
        using var renderer = Renderer();
        await renderer.RenderAsync(Request(kernel));
        await renderer.RenderAsync(Request(coelba));
        _map.Calls.Clear();

        await renderer.RemoveAsync(Request(kernel));

        _map.Calls.Should().Equal("hide-tiles");
    }

    [Fact]
    public async Task While_a_silos_style_cannot_be_read_it_draws_as_the_vector_renderer_does()
    {
        _tiles.SiloInfo[Coelba] = null;
        var kernel = new KernelLayerProvider().With(Pole("k"));
        var coelba = Silo(Coelba).With(Pole("c"));
        using var renderer = Renderer();

        await renderer.RenderAsync(Request(kernel));
        var drawn = await renderer.RenderAsync(Request(coelba));

        drawn.Should().Be(1);
        coelba.GetAllCalls.Should().Be(1);
        kernel.GetAllCalls.Should().Be(0, "the kernel's style is still read");
    }

    // ── Editing a silo's features (XD01-495) ──────────────────────────────────

    private static KernelLayerProvider EditableSilo(string domain) => new(KernelLayerProvider.Kernel, "https://gw.example/api/geoassets/", domain);

    [Fact]
    public async Task A_silos_tiles_are_shown_editable_only_when_its_entry_may_edit()
    {
        using var renderer = Renderer();

        await renderer.RenderAsync(Request(Silo(Coelba).With(Pole("c"))));
        await renderer.RenderAsync(Request(EditableSilo(Cemar).With(Pole("m"))));
        await renderer.RenderAsync(Request(new ValidatingAssetProvider(EditableSilo("enel.local"))));
        await renderer.RenderAsync(Request(new KernelLayerProvider().With(Pole("k"))));

        _tiles.SiloShows.Should().Equal((Coelba, false), (Cemar, true), ("enel.local", true));
        _map.Calls.Should().Contain("show-tiles", "the kernel's style is shown with the call it always made");
    }

    [Fact]
    public async Task A_silo_with_one_editable_entry_among_read_only_ones_is_shown_editable()
    {
        using var renderer = Renderer();
        var readOnly = Silo(Coelba).With(Pole("c"));
        var editable = EditableSilo(Coelba).With(Pole("d"));

        await renderer.RenderAsync(Request(readOnly));
        await renderer.RenderAsync(Request(editable));
        await renderer.RemoveAsync(Request(editable));
        await renderer.RenderAsync(Request(readOnly));

        _tiles.SiloShows.Should().Equal((Coelba, false), (Coelba, true), (Coelba, false));
    }

    [Fact]
    public async Task A_silo_write_asks_for_that_silos_style_to_be_re_read_a_kernel_write_does_not()
    {
        var kernel = new KernelLayerProvider().With(Pole("k"));
        var coelba = EditableSilo(Coelba).With(Pole("c"), Pole("d"));
        using var renderer = Renderer();
        await renderer.RenderAsync(Request(kernel));
        await renderer.RenderAsync(Request(coelba));

        kernel.Update(Pole("k"));
        _tiles.NotifiedWrites.Should().BeEmpty("the kernel's style already follows the active repository's writes");

        coelba.Update(Pole("c"));
        coelba.Add(Pole("e"));
        coelba.Delete("d");

        _tiles.NotifiedWrites.Should().Equal(Coelba, Coelba, Coelba);
    }

    [Fact]
    public async Task A_rejected_write_shows_the_tile_copy_again_and_takes_its_overlay_off()
    {
        var coelba = EditableSilo(Coelba).With(Pole("c"));
        using var renderer = Renderer();
        await renderer.RenderAsync(Request(coelba));
        coelba.Update(Pole("c"));
        _map.Calls.Should().EndWith(["render:c", "hidden@coelba.local:[c]"]);
        _map.Calls.Clear();

        coelba.Reject("c");

        _map.Calls.Should().Equal("hidden@coelba.local:[]", "remove:c");
        _tiles.SiloHidden[(Div, Coelba)].Should().BeEmpty();
    }

    [Fact]
    public async Task A_rejected_delete_shows_the_tile_copy_again()
    {
        var coelba = EditableSilo(Coelba).With(Pole("c"));
        using var renderer = Renderer();
        await renderer.RenderAsync(Request(coelba));
        coelba.Delete("c");
        _tiles.SiloHidden[(Div, Coelba)].Should().Equal("c");
        _map.Calls.Clear();

        coelba.Reject("c", FeatureWriteKind.Delete);

        _map.Calls.Should().Equal("hidden@coelba.local:[]");
    }

    [Fact]
    public async Task A_rejected_write_of_the_kernels_entry_is_released_the_same_way()
    {
        var kernel = new KernelLayerProvider().With(Pole("a"));
        using var renderer = Renderer();
        await renderer.RenderAsync(Request(kernel));
        kernel.Update(Pole("a"));
        _map.Calls.Clear();

        kernel.Reject("a");

        _map.Calls.Should().Equal("hidden:[]", "remove:a");
    }

    [Fact]
    public async Task A_rejected_write_of_the_selected_feature_keeps_its_overlay_and_hidden_tile_copy()
    {
        var coelba = EditableSilo(Coelba).With(Pole("c"));
        using var renderer = Renderer();
        await renderer.RenderAsync(Request(coelba));
        _selection.Select(coelba.GetById("c")!);
        coelba.Update(Pole("c"));
        _map.Calls.Clear();

        coelba.Reject("c");

        _map.Calls.Should().BeEmpty("the selection still draws it as the overlay over its hidden tile copy");
        _tiles.SiloHidden[(Div, Coelba)].Should().Equal("c");
    }

    [Fact]
    public async Task A_rejection_after_the_entry_is_removed_does_nothing()
    {
        var coelba = EditableSilo(Coelba).With(Pole("c"));
        var cemar = EditableSilo(Cemar).With(Pole("m"));
        using var renderer = Renderer();
        await renderer.RenderAsync(Request(coelba));
        await renderer.RenderAsync(Request(cemar));
        coelba.HasRejectionSubscribers.Should().BeTrue();
        coelba.Update(Pole("c"));

        await renderer.RemoveAsync(Request(coelba));
        _map.Calls.Clear();
        coelba.Reject("c");

        coelba.HasRejectionSubscribers.Should().BeFalse();
        cemar.HasRejectionSubscribers.Should().BeTrue();
        _map.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Dispose_stops_following_rejections()
    {
        var coelba = EditableSilo(Coelba).With(Pole("c"));
        var renderer = Renderer();
        await renderer.RenderAsync(Request(coelba));

        renderer.Dispose();

        coelba.HasRejectionSubscribers.Should().BeFalse();
    }

    // ── A selected silo feature drawn only from its tiles (XD01-495) ──────────

    [Fact]
    public async Task Selecting_a_silo_feature_held_only_by_its_server_reads_it_whole_then_draws_it_over_its_hidden_tile_copy()
    {
        var coelba = Silo(Coelba).With(Pole("c")).OnServer(Pole("x"));
        using var renderer = Renderer();
        await renderer.RenderAsync(Request(coelba));
        _map.Calls.Clear();

        _selection.Select(Pole("x"));

        coelba.RemoteReads.Should().Equal("x");
        _map.Calls.Should().Equal("render:x", "hidden@coelba.local:[x]");
    }

    [Fact]
    public async Task Selecting_a_silo_feature_its_entry_holds_reads_nothing_from_the_server()
    {
        var coelba = Silo(Coelba).With(Pole("c")).OnServer(Pole("c"));
        using var renderer = Renderer();
        await renderer.RenderAsync(Request(coelba));

        _selection.Select(coelba.GetById("c")!);

        coelba.RemoteReads.Should().BeEmpty();
    }

    [Fact]
    public async Task Only_a_silos_state_reads_a_selected_feature_from_its_server_never_the_kernels()
    {
        var kernel = new KernelLayerProvider().With(Pole("k")).OnServer(Pole("x"));
        using var renderer = Renderer();
        await renderer.RenderAsync(Request(kernel));
        _map.Calls.Clear();

        _selection.Select(Pole("x"));

        kernel.RemoteReads.Should().BeEmpty();
        _map.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task With_the_kernel_and_a_silo_the_silos_server_is_asked_once_and_the_kernel_never()
    {
        var kernel = new KernelLayerProvider().With(Pole("k")).OnServer(Pole("x"));
        var coelba = Silo(Coelba).With(Pole("c")).OnServer(Pole("x"));
        using var renderer = Renderer();
        await renderer.RenderAsync(Request(kernel));
        await renderer.RenderAsync(Request(coelba));
        _map.Calls.Clear();

        _selection.Select(Pole("x"));

        kernel.RemoteReads.Should().BeEmpty();
        coelba.RemoteReads.Should().Equal("x");
        _map.Calls.Should().Equal("render:x", "hidden@coelba.local:[x]");
    }

    [Fact]
    public async Task A_feature_the_silos_server_does_not_have_draws_nothing()
    {
        var coelba = Silo(Coelba).With(Pole("c"));
        using var renderer = Renderer();
        await renderer.RenderAsync(Request(coelba));
        _map.Calls.Clear();

        _selection.Select(Pole("gone"));

        coelba.RemoteReads.Should().Equal("gone");
        _map.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task A_read_answered_after_the_selection_moved_on_draws_nothing()
    {
        var coelba = Silo(Coelba).With(Pole("c")).OnServer(Pole("x"));
        using var renderer = Renderer();
        await renderer.RenderAsync(Request(coelba));
        coelba.HoldRemoteReads();
        _selection.Select(Pole("x"));
        _selection.Select(coelba.GetById("c")!);
        _map.Calls.Clear();

        coelba.ReleaseRemoteReads();

        coelba.RemoteReads.Should().Equal("x");
        _map.Calls.Should().NotContain("render:x");
        _tiles.SiloHidden[(Div, Coelba)].Should().Equal("c");
    }

    [Fact]
    public async Task A_read_answered_after_deselection_draws_nothing()
    {
        var coelba = Silo(Coelba).With(Pole("c")).OnServer(Pole("x"));
        using var renderer = Renderer();
        await renderer.RenderAsync(Request(coelba));
        coelba.HoldRemoteReads();
        _selection.Select(Pole("x"));
        _selection.Clear();
        _map.Calls.Clear();

        coelba.ReleaseRemoteReads();

        _map.Calls.Should().BeEmpty();
    }
}
