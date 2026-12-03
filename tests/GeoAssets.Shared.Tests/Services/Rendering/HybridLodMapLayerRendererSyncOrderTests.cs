using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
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
/// XD01-574 — <see cref="HybridLodMapLayerRenderer"/>'s syncs of one style (a write, its rejection, a selection change, a
/// viewport pass) start without waiting for each other, and each plans against what the one before it committed. They
/// run one at a time, each planned once the one before has applied its calls, so the map's overlay and hidden tile copies
/// end as the latest plan left them: an older sync's hidden set, still waiting for its render, never lands after a newer
/// one's. The map's calls are held with <see cref="LayerRecordingMapInterop.WhileRenderingFeature"/>.
/// </summary>
public sealed class HybridLodMapLayerRendererSyncOrderTests
{
    private const string Div = "geoassets-map";
    private const string Coelba = "coelba.local";
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(10);

    private readonly LayerRecordingMapInterop _map = new();
    private readonly FakeTileLayerInterop _tiles;
    private readonly FeatureSelectionState _selection = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));
    private readonly Dictionary<IAssetProvider, ProviderEntry> _entries = [];

    public HybridLodMapLayerRendererSyncOrderTests() => _tiles = new FakeTileLayerInterop(_map);

    private HybridLodMapLayerRenderer Renderer() =>
        new(_map, new FeatureRenderPipeline(),
            Options.Create(new MapInteropOptions
            {
                RenderMode = MapRenderMode.MapLibre,
                MapLibre = new MapLibreOptions { StyleUrl = MapLibreOptions.DefaultStyleUrl }
            }),
            _tiles, _selection, new ApiScopeRoutes(new Uri("https://gw.example/"), "api://kernel/access_as_user"), _time);

    private static KernelLayerProvider EditableSilo() => new(KernelLayerProvider.Kernel, "https://gw.example/api/geoassets/", Coelba);

    private static GeoFeature Pole(string id) =>
        new() { Id = id, Geometry = new GeoPoint(-38.5, -12.9), Properties = new GeoFeatureProperties { Name = id } };

    private MapLayerRenderRequest Request(IAssetProvider provider)
    {
        if (!_entries.TryGetValue(provider, out var entry))
            _entries[provider] = entry = new ProviderEntry { Name = "Entry", Provider = provider };
        return MapLayerRenderRequest.For(Div, entry);
    }

    /// <summary>Holds the first render of <paramref name="featureId"/> until the answer is completed.</summary>
    private TaskCompletionSource HoldFirstRenderOf(string featureId)
    {
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var once = 0;
        _map.WhileRenderingFeature = feature =>
            string.Equals(feature.Id, featureId, StringComparison.Ordinal) && Interlocked.Exchange(ref once, 1) == 0
                ? held.Task
                : Task.CompletedTask;
        return held;
    }

    /// <summary>The overlay features on the map, replayed from the renders and removals in <paramref name="calls"/>.</summary>
    private static IReadOnlyList<string> Overlay(IEnumerable<string> calls)
    {
        var drawn = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var call in calls)
        {
            if (call.StartsWith("render:", StringComparison.Ordinal)) drawn.Add(call["render:".Length..]);
            else if (call.StartsWith("remove:", StringComparison.Ordinal)) drawn.Remove(call["remove:".Length..]);
        }
        return [.. drawn];
    }

    [Fact]
    public async Task A_rejection_while_the_writes_render_is_on_its_way_ends_with_the_tile_copy_shown_and_no_overlay()
    {
        var coelba = EditableSilo().With(Pole("c"));
        using var renderer = Renderer();
        await renderer.RenderAsync(Request(coelba));
        _map.Calls.Clear();
        var render = HoldFirstRenderOf("c");

        // The write's sync plans {c} hidden and waits for its render; the server refuses the write meanwhile.
        coelba.Update(Pole("c"));
        coelba.Reject("c");
        render.SetResult();
        await _map.CallsReached(4).WaitAsync(Settle);

        _map.CallsSnapshot().Should().Equal(
            ["render:c", "hidden@coelba.local:[c]", "hidden@coelba.local:[]", "remove:c"],
            "the rejection's sync plans and applies only once the write's has applied all its calls");
        _tiles.SiloHidden[(Div, Coelba)].Should().BeEmpty("the refused feature's tile copy — the server's version — shows again");
        Overlay(_map.CallsSnapshot()).Should().BeEmpty();
    }

    [Fact]
    public async Task Syncs_started_while_one_is_applying_end_in_the_latest_plans_state()
    {
        var coelba = EditableSilo().With(Pole("c"), Pole("d"), Pole("e"));
        using var renderer = Renderer();
        await renderer.RenderAsync(Request(coelba));
        _map.Calls.Clear();
        var render = HoldFirstRenderOf("c");

        coelba.Update(Pole("c"));
        coelba.Update(Pole("d"));
        _selection.Select(coelba.GetById("e")!);
        coelba.Reject("c");
        render.SetResult();
        // The write of c, then one plan of the latest state (e selected, d written, c refused), then the selection's redraw.
        await _map.CallsReached(7).WaitAsync(Settle);

        var calls = _map.CallsSnapshot();
        calls.Should().Equal(
            "render:c", "hidden@coelba.local:[c]",
            "render:e", "render:d", "hidden@coelba.local:[d,e]", "remove:c",
            "render:e");
        _tiles.SiloHidden[(Div, Coelba)].Should().Equal("d", "e");
        Overlay(calls).Should().Equal("d", "e");
    }

    [Fact]
    public async Task A_sync_cancelled_before_all_its_calls_reached_the_map_has_the_next_sync_send_everything_again()
    {
        var kernel = new KernelLayerProvider().With(Pole("a"), Pole("b"));
        using var renderer = Renderer();
        await renderer.RenderAsync(Request(kernel));
        kernel.Update(Pole("a"));
        kernel.Update(Pole("b"));
        _map.Calls.Clear();
        var render = HoldFirstRenderOf("a");
        using var pass = new CancellationTokenSource();

        // A viewport pass redraws the overlay; a newer pass supersedes it while its first render is on its way.
        var superseded = renderer.RenderViewportAsync(Request(kernel), new ViewportQuery(new BoundingBox(-38.6, -13.05, -38.4, -12.8), 16), pass.Token);
        await pass.CancelAsync();
        render.SetResult();
        await FluentActions.Awaiting(() => superseded).Should().ThrowAsync<OperationCanceledException>();
        _map.CallsSnapshot().Should().Equal("render:a");

        // Nothing changed since, yet b was never drawn nor its hidden set sent: the next sync sends it all.
        _selection.Clear();
        await _map.CallsReached(4).WaitAsync(Settle);

        _map.CallsSnapshot().Should().Equal("render:a", "render:a", "render:b", "hidden:[a,b]");
        _tiles.Hidden[Div].Should().Equal("a", "b");
    }

    [Fact]
    public async Task Removing_the_entry_waits_for_a_sync_still_applying_so_nothing_it_draws_stays_on_the_map()
    {
        var coelba = EditableSilo().With(Pole("c"));
        using var renderer = Renderer();
        await renderer.RenderAsync(Request(coelba));
        _map.Calls.Clear();
        var render = HoldFirstRenderOf("c");

        coelba.Update(Pole("c"));
        var removal = renderer.RemoveAsync(Request(coelba));
        removal.IsCompleted.Should().BeFalse("the write's sync is still applying its calls");
        render.SetResult();
        await removal.WaitAsync(Settle);

        _map.CallsSnapshot().Should().Equal("render:c", "hidden@coelba.local:[c]", "hide-tiles@coelba.local", "remove:c");
        Overlay(_map.CallsSnapshot()).Should().BeEmpty();
    }
}
