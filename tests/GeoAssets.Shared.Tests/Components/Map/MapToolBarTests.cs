using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Components.Map;
using GeoAssets.Shared.Interfaces;
using GeoAssets.Shared.Services;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Map;

/// <summary>
/// XD01-687 — bUnit coverage of <see cref="MapToolBar"/>, the map's one tool bar, hosted as <c>MapWorkspace</c> hosts it
/// (<see cref="MapToolBarHost"/>): its modes (the map starts in Navigate; Select and Draw exclude each other), the split
/// buttons and their menus, the context strip, the selection chip in every mode, the notices, Draw disabled on a read-only
/// entry, the toolbar keyboard pattern, the single-key shortcuts and the choices remembered per user and tenant.
/// </summary>
public sealed partial class MapToolBarTests : BunitContext
{
    private const string Key = "geoassets.mapTools.user-1.kernel";

    private readonly TestAssetProvider _repo = new();
    private readonly DrawRecordingMapInterop _map = new();
    private readonly PendingDrawTypeState _pending = new();
    private readonly MemoryMapToolPreferenceStore _store = new();

    private readonly AssetType _pole = new() { Name = "Pole", AllowedGeometryType = GeometryType.Point };
    private readonly AssetType _transformer = new() { Name = "Transformer", AllowedGeometryType = GeometryType.Point };
    private readonly AssetType _wire = new() { Name = "Wire", AllowedGeometryType = GeometryType.LineString };
    private readonly AssetType _zone = new() { Name = "Zone", AllowedGeometryType = GeometryType.Polygon };
    private readonly AssetType _generic = new() { Name = "Generic", AllowedGeometryType = null };

    public MapToolBarTests()
    {
        foreach (var type in new[] { _pole, _transformer, _wire, _zone, _generic }) _repo.AddAssetType(type);

        Services.AddSingleton<IJsonStringLocalizer>(new EchoLocalizer());
        Services.AddSingleton<IAssetProvider>(_repo);
        Services.AddSingleton<IMapInterop>(_map);
        Services.AddSingleton<IPendingDrawTypeState>(_pending);
        Services.AddSingleton<IMapToolPreferenceStore>(_store);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private IRenderedComponent<MapToolBarHost> RenderBar(
        MapDrawDisabledReason? disabled = null, string? key = Key, int count = 0, bool busy = false,
        MapSelectionNotice? notice = null, bool createOrder = true) =>
        Render<MapToolBarHost>(p => p
            .Add(h => h.DrawDisabledReason, disabled)
            .Add(h => h.PreferencesKey, key)
            .Add(h => h.InitialCount, count)
            .Add(h => h.InitialBusy, busy)
            .Add(h => h.InitialNotice, notice)
            .Add(h => h.HandlesCreateOrder, createOrder));

    private static IElement Bar(IRenderedComponent<MapToolBarHost> host) => host.Find(".map-tool-bar");

    private static string ModeOf(IRenderedComponent<MapToolBarHost> host) => Bar(host).GetAttribute("data-mode")!;

    private static IElement Segment(IRenderedComponent<MapToolBarHost> host, string segment) =>
        host.Find($".map-tool-segment[data-segment=\"{segment}\"]");

    private static IElement Caret(IRenderedComponent<MapToolBarHost> host, string menu) =>
        host.Find($".map-tool-caret[data-menu=\"{menu}\"]");

    private static IElement? Menu(IRenderedComponent<MapToolBarHost> host, string menu) =>
        host.FindAll($".map-tool-menu[data-menu=\"{menu}\"]").SingleOrDefault();

    private static IElement? Context(IRenderedComponent<MapToolBarHost> host) =>
        host.FindAll(".map-tool-context").SingleOrDefault();

    private static IElement? Chip(IRenderedComponent<MapToolBarHost> host) =>
        host.FindAll(".map-selection-chip").SingleOrDefault();

    private static MapToolBar Instance(IRenderedComponent<MapToolBarHost> host) => host.FindComponent<MapToolBar>().Instance;

    private static IElement TypeItem(IRenderedComponent<MapToolBarHost> host, string group, AssetType type) =>
        host.Find($".map-draw-group[data-group=\"{group}\"] .map-draw-item[data-type-id=\"{type.Id}\"]");

    private static IElement ShapeItem(IRenderedComponent<MapToolBarHost> host, string geometry) =>
        host.Find($".map-draw-group[data-group=\"untyped\"] .map-draw-item[data-geometry=\"{geometry}\"]");

    private static void PickType(IRenderedComponent<MapToolBarHost> host, AssetType type, string group)
    {
        Caret(host, "draw").Click();
        TypeItem(host, group, type).Click();
    }

    private static Task Shortcut(IRenderedComponent<MapToolBarHost> host, string key, bool gestureInProgress = false) =>
        Instance(host).OnMapToolShortcutFromJs(key, gestureInProgress);

    private void Remember(MapToolPreferences preferences, string key = Key) => _store.Values[key] = preferences.ToJson();

    private static string Announcement(IRenderedComponent<MapToolBarHost> host) => host.Find(".map-tool-announcer").TextContent;

    // ── Modes ────────────────────────────────────────────────────────────────

    [Fact]
    public void The_map_starts_in_Navigate()
    {
        var host = RenderBar();

        var bar = Bar(host);
        bar.GetAttribute("role").Should().Be("toolbar");
        bar.GetAttribute("aria-label").Should().Be("map.tools.toolbar");
        ModeOf(host).Should().Be("navigate");
        Segment(host, "navigate").GetAttribute("aria-pressed").Should().Be("true");
        Segment(host, "select").GetAttribute("aria-pressed").Should().Be("false");
        Segment(host, "draw").GetAttribute("aria-pressed").Should().Be("false");
        Context(host).Should().BeNull("Navigate has no context strip");
        Chip(host).Should().BeNull("nothing is selected");
        Menu(host, "select").Should().BeNull();
        Menu(host, "draw").Should().BeNull();
        host.Instance.Events.Should().BeEmpty();
        _map.DrawCalls.Should().BeEmpty();
        Instance(host).Mode.Should().Be(MapToolMode.Navigate);
    }

    [Fact]
    public void Every_segment_names_its_shortcut_in_its_label_and_tooltip()
    {
        var host = RenderBar();

        foreach (var (segment, labelKey, shortcut) in new[] { ("navigate", "map.tools.navigate", "N"), ("select", "map.tools.select", "S"), ("draw", "map.tools.draw", "D") })
        {
            var button = Segment(host, segment);
            var expected = $"map.tools.shortcut({labelKey}|{shortcut})";
            button.GetAttribute("title").Should().Be(expected);
            button.GetAttribute("aria-label").Should().Be(expected);
            button.QuerySelector(".map-tool-label")!.TextContent.Should().Contain(labelKey, "below 576 px only the label span is hidden");
        }
    }

    [Fact]
    public void Select_main_button_arms_Click_by_default()
    {
        var host = RenderBar();

        Segment(host, "select").Click();

        host.Instance.RequestedTools.Should().Equal(MapSelectionTool.ClickToggle);
        ModeOf(host).Should().Be("select");
        Instance(host).Mode.Should().Be(MapToolMode.Select);
        Segment(host, "select").GetAttribute("aria-pressed").Should().Be("true");
        Segment(host, "navigate").GetAttribute("aria-pressed").Should().Be("false");
        var context = Context(host)!;
        context.GetAttribute("data-context").Should().Be("select");
        context.QuerySelectorAll(".map-tool-subtool").Select(b => b.GetAttribute("data-tool")).Should().Equal("click", "box", "fence");
        context.QuerySelector(".map-tool-subtool[data-tool=\"click\"]")!.GetAttribute("aria-pressed").Should().Be("true");
        context.QuerySelector(".map-tool-subtool[data-tool=\"box\"]")!.GetAttribute("aria-pressed").Should().Be("false");
    }

    [Fact]
    public void Select_main_button_arms_the_last_used_sub_tool()
    {
        Remember(MapToolPreferences.Default with { LastSelectTool = MapSelectionTool.Fence });
        var host = RenderBar();

        Segment(host, "select").Click();

        host.Instance.RequestedTools.Should().Equal(MapSelectionTool.Fence);
        Context(host)!.QuerySelector(".map-tool-subtool[data-tool=\"fence\"]")!.GetAttribute("aria-pressed").Should().Be("true");
    }

    [Fact]
    public void Select_main_button_while_in_Select_stays()
    {
        var host = RenderBar();
        Segment(host, "select").Click();

        Segment(host, "select").Click();

        host.Instance.RequestedTools.Should().Equal(MapSelectionTool.ClickToggle);
        ModeOf(host).Should().Be("select");
    }

    [Theory]
    [InlineData("box", MapSelectionTool.Box)]
    [InlineData("fence", MapSelectionTool.Fence)]
    [InlineData("click", MapSelectionTool.ClickToggle)]
    public void A_context_strip_sub_tool_arms_that_tool(string tool, MapSelectionTool expected)
    {
        var host = RenderBar();
        Segment(host, "select").Click();

        Context(host)!.QuerySelector($".map-tool-subtool[data-tool=\"{tool}\"]")!.Click();

        host.Instance.RequestedTools.Last().Should().Be(expected);
        ModeOf(host).Should().Be("select");
        Context(host)!.QuerySelector($".map-tool-subtool[data-tool=\"{tool}\"]")!.GetAttribute("aria-pressed").Should().Be("true");
    }

    [Fact]
    public async Task Select_tools_stay_armed_after_a_selection()
    {
        var host = RenderBar();
        await Segment(host, "select").ClickAsync(new MouseEventArgs());
        await Context(host)!.QuerySelector(".map-tool-subtool[data-tool=\"box\"]")!.ClickAsync(new MouseEventArgs());

        await host.InvokeAsync(() => host.Instance.SetSelection(3));

        ModeOf(host).Should().Be("select");
        host.Instance.SelectionTool.Should().Be(MapSelectionTool.Box);
        host.Instance.RequestedTools.Should().NotContain(MapSelectionTool.None);
    }

    [Fact]
    public void Select_caret_opens_its_menu_whose_pick_arms_the_tool_and_closes_it()
    {
        var host = RenderBar();

        Caret(host, "select").Click();

        var menu = Menu(host, "select")!;
        menu.GetAttribute("role").Should().Be("menu");
        Caret(host, "select").GetAttribute("aria-haspopup").Should().Be("menu");
        Caret(host, "select").GetAttribute("aria-expanded").Should().Be("true");
        menu.QuerySelectorAll("[role=\"menuitemradio\"]").Select(i => i.GetAttribute("data-tool")).Should().Equal("click", "box", "fence");
        host.Instance.Events.Should().BeEmpty("opening the menu arms nothing");

        menu.QuerySelector("[data-tool=\"box\"]")!.Click();

        host.Instance.RequestedTools.Should().Equal(MapSelectionTool.Box);
        Menu(host, "select").Should().BeNull();
        Caret(host, "select").GetAttribute("aria-expanded").Should().Be("false");
        ModeOf(host).Should().Be("select");
    }

    [Fact]
    public void Navigate_from_Select_disarms_the_selection_tool()
    {
        var host = RenderBar();
        Segment(host, "select").Click();

        Segment(host, "navigate").Click();

        host.Instance.RequestedTools.Should().Equal(MapSelectionTool.ClickToggle, MapSelectionTool.None);
        ModeOf(host).Should().Be("navigate");
        Context(host).Should().BeNull();
    }

    [Fact]
    public async Task The_selection_tool_reset_by_the_host_brings_the_bar_back_to_Navigate()
    {
        var host = RenderBar();
        await Segment(host, "select").ClickAsync(new MouseEventArgs());

        await host.InvokeAsync(() => host.Instance.SetSelectionTool(MapSelectionTool.None));

        ModeOf(host).Should().Be("navigate");
    }

    // ── Draw ─────────────────────────────────────────────────────────────────

    [Fact]
    public void Picking_a_typed_point_arms_drawing_at_once_with_its_type_pending_and_snapping_to_lines()
    {
        var host = RenderBar();

        PickType(host, _pole, "points");

        _pending.AssetTypeId.Should().Be(_pole.Id.ToString());
        _map.Calls.Should().Contain("enable:Point");
        _map.Calls.Should().Contain(c => c.StartsWith("snap:", StringComparison.Ordinal) && c.Contains(_wire.Id.ToString(), StringComparison.Ordinal),
            "a point type snaps onto the line types (XD01-119)");
        var calls = _map.Calls.ToList();
        calls.FindIndex(c => c.StartsWith("snap:", StringComparison.Ordinal))
            .Should().BeLessThan(calls.IndexOf("enable:Point"), "the snap scope is set before the draw tool is armed");
        host.Instance.DrawEvents.Should().Equal("draw:Point");
        ModeOf(host).Should().Be("draw");
        Instance(host).Mode.Should().Be(MapToolMode.Draw);
        Menu(host, "draw").Should().BeNull("picking closes the menu");
        Segment(host, "draw").GetAttribute("aria-pressed").Should().Be("true");
    }

    [Fact]
    public void The_draw_context_shows_the_type_its_geometry_a_hint_and_Cancel()
    {
        var host = RenderBar();

        PickType(host, _wire, "lines");

        var context = Context(host)!;
        context.GetAttribute("data-context").Should().Be("draw");
        context.TextContent.Should().Contain("Wire").And.Contain("map.draw.line");
        context.QuerySelector(".map-tool-hint")!.TextContent.Should().Contain("map.tools.draw.hint.line");
        context.QuerySelector(".map-tool-cancel")!.TextContent.Should().Contain("draw.cancel");
    }

    [Theory]
    [InlineData("point", GeometryType.Point)]
    [InlineData("line", GeometryType.LineString)]
    [InlineData("polygon", GeometryType.Polygon)]
    public void Without_type_arms_the_bare_shape_with_nothing_pending_and_unscoped_snapping(string shape, GeometryType geometry)
    {
        _pending.Set(_pole.Id.ToString());
        var host = RenderBar();

        Caret(host, "draw").Click();
        ShapeItem(host, shape).Click();

        _pending.AssetTypeId.Should().BeNull();
        _map.Calls.Should().Contain("snap-clear").And.Contain("enable:" + geometry);
        host.Instance.DrawEvents.Should().Equal("draw:" + geometry);
        ModeOf(host).Should().Be("draw");
        Context(host)!.QuerySelector(".map-tool-hint")!.TextContent.Should().Contain("map.tools.draw.hint." + shape);
    }

    [Fact]
    public void Cancel_ends_the_drawing_and_returns_to_Navigate()
    {
        var host = RenderBar();
        PickType(host, _zone, "polygons");
        _map.Reset();

        Context(host)!.QuerySelector(".map-tool-cancel")!.Click();

        _map.Calls.Should().Contain("disable");
        _pending.AssetTypeId.Should().BeNull();
        host.Instance.DrawEvents.Should().Equal("draw:Polygon", "draw:null");
        ModeOf(host).Should().Be("navigate");
        Context(host).Should().BeNull();
    }

    [Fact]
    public void Navigate_from_Draw_cancels_the_drawing()
    {
        var host = RenderBar();
        PickType(host, _pole, "points");
        _map.Reset();

        Segment(host, "navigate").Click();

        _map.Calls.Should().Contain("disable");
        _pending.AssetTypeId.Should().BeNull();
        host.Instance.DrawEvents.Last().Should().Be("draw:null");
        ModeOf(host).Should().Be("navigate");
    }

    [Fact]
    public void Draw_main_button_without_a_last_choice_opens_the_Draw_menu()
    {
        var host = RenderBar();

        Segment(host, "draw").Click();

        Menu(host, "draw").Should().NotBeNull();
        ModeOf(host).Should().Be("navigate");
        _map.DrawCalls.Should().BeEmpty();
    }

    [Fact]
    public void Draw_main_button_arms_the_last_choice()
    {
        Remember(MapToolPreferences.Default with { LastDrawChoice = new MapDrawChoice(_wire.Id, GeometryType.LineString) });
        var host = RenderBar();

        Segment(host, "draw").Click();

        Menu(host, "draw").Should().BeNull();
        _pending.AssetTypeId.Should().Be(_wire.Id.ToString());
        _map.DrawCalls.Should().Equal("enable:LineString");
        ModeOf(host).Should().Be("draw");
    }

    [Fact]
    public void Draw_main_button_rearms_the_last_untyped_shape()
    {
        var host = RenderBar();
        Caret(host, "draw").Click();
        ShapeItem(host, "polygon").Click();
        Context(host)!.QuerySelector(".map-tool-cancel")!.Click();
        _map.Reset();

        Segment(host, "draw").Click();

        _map.DrawCalls.Should().Equal("enable:Polygon");
        _pending.AssetTypeId.Should().BeNull();
    }

    [Fact]
    public void Draw_main_button_with_a_last_choice_whose_type_was_deleted_opens_the_menu()
    {
        Remember(MapToolPreferences.Default with { LastDrawChoice = new MapDrawChoice(Guid.NewGuid(), GeometryType.Point) });
        var host = RenderBar();

        Segment(host, "draw").Click();

        Menu(host, "draw").Should().NotBeNull();
        _map.DrawCalls.Should().BeEmpty();
        ModeOf(host).Should().Be("navigate");
    }

    // ── Mutual exclusion ─────────────────────────────────────────────────────

    [Fact]
    public void Arming_Draw_from_Select_disarms_the_selection_tool()
    {
        var host = RenderBar();
        Segment(host, "select").Click();
        Context(host)!.QuerySelector(".map-tool-subtool[data-tool=\"box\"]")!.Click();

        PickType(host, _pole, "points");

        host.Instance.RequestedTools.Last().Should().Be(MapSelectionTool.None);
        host.Instance.SelectionTool.Should().Be(MapSelectionTool.None);
        ModeOf(host).Should().Be("draw");
        Segment(host, "select").GetAttribute("aria-pressed").Should().Be("false");
        Segment(host, "draw").GetAttribute("aria-pressed").Should().Be("true");
    }

    [Fact]
    public void Arming_Select_from_Draw_ends_the_drawing()
    {
        var host = RenderBar();
        PickType(host, _pole, "points");

        Segment(host, "select").Click();

        _pending.AssetTypeId.Should().BeNull();
        host.Instance.DrawEvents.Last().Should().Be("draw:null");
        host.Instance.RequestedTools.Last().Should().Be(MapSelectionTool.ClickToggle);
        ModeOf(host).Should().Be("select");
        Context(host)!.GetAttribute("data-context").Should().Be("select");
    }

    [Fact]
    public void The_active_mode_and_sub_tool_are_always_visible()
    {
        var host = RenderBar();

        Segment(host, "select").Click();
        Context(host)!.QuerySelector(".map-tool-subtool[data-tool=\"fence\"]")!.Click();
        host.FindAll(".map-tool-segment[aria-pressed=\"true\"]").Select(s => s.GetAttribute("data-segment")).Should().Equal("select");
        host.FindAll(".map-tool-subtool[aria-pressed=\"true\"]").Select(s => s.GetAttribute("data-tool")).Should().Equal("fence");

        PickType(host, _zone, "polygons");
        host.FindAll(".map-tool-segment[aria-pressed=\"true\"]").Select(s => s.GetAttribute("data-segment")).Should().Equal("draw");
        Context(host)!.TextContent.Should().Contain("Zone");
    }
}
