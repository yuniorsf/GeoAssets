using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using GeoAssets.Shared.Components.Map;
using GeoAssets.Shared.Interfaces;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Map;

/// <summary>
/// XD01-687 — the WAI-ARIA toolbar pattern (one tab stop, arrows between controls, Alt+↓ opens a segment's menu), the
/// single-key shortcuts (<see cref="MapToolBar.OnMapToolShortcutFromJs"/>, attached through
/// <c>GeoAssets.mapToolShortcuts</c>), the live region and the host's API.
/// </summary>
public sealed partial class MapToolBarTests
{
    /// <summary>A bar control's name: its segment, else its menu's caret (<c>select-caret</c>), else its first class.</summary>
    private static string NameOf(IElement element) =>
        element.GetAttribute("data-segment")
        ?? (element.GetAttribute("data-menu") is { } menu ? menu + "-caret" : null)
        ?? element.GetAttribute("data-type-id")
        ?? element.ClassName ?? string.Empty;

    /// <summary>The bar's one tab stop (the control with tabindex 0).</summary>
    private static string TabStop(IRenderedComponent<MapToolBarHost> host) =>
        NameOf(Bar(host).QuerySelectorAll("[tabindex=\"0\"]").Should().ContainSingle("the bar is one tab stop").Subject);

    private static void Press(IElement element, string key, bool alt = false) =>
        element.KeyDown(new KeyboardEventArgs { Key = key, AltKey = alt });

    /// <summary>
    /// The element references of the controls just rendered, by <see cref="NameOf"/>: bUnit prints an element's reference
    /// id only in the render that created it, so they are read right after that render.
    /// </summary>
    private static Dictionary<string, string> ReferencesOf(IEnumerable<IElement> elements) =>
        elements
            .Where(e => !string.IsNullOrEmpty(e.GetAttribute("blazor:elementReference")))
            .ToDictionary(NameOf, e => e.GetAttribute("blazor:elementReference")!, StringComparer.Ordinal);

    /// <summary>The element reference the last FocusAsync call moved focus to.</summary>
    private string LastFocusedReference()
    {
        var focus = JSInterop.Invocations.Where(i => string.Equals(i.Identifier, "Blazor._internal.domWrapper.focus", StringComparison.Ordinal))
            .Should().NotBeEmpty().And.Subject.Last();
        return focus.Arguments[0].Should().BeOfType<ElementReference>().Subject.Id;
    }

    // ── Toolbar keyboard ─────────────────────────────────────────────────────

    [Fact]
    public void The_bar_is_one_tab_stop_starting_on_Navigate()
    {
        var host = RenderBar(count: 2);

        TabStop(host).Should().Be("navigate");
        Bar(host).QuerySelectorAll("button").Where(b => !string.Equals(b.GetAttribute("tabindex"), "0", StringComparison.Ordinal))
            .Should().OnlyContain(b => string.Equals(b.GetAttribute("tabindex"), "-1", StringComparison.Ordinal), "every other control is reached with the arrows");
    }

    [Fact]
    public void The_bar_stays_one_tab_stop_in_every_mode()
    {
        var host = RenderBar(count: 2);

        Segment(host, "select").Click();
        TabStop(host).Should().NotBeNullOrEmpty();
        PickType(host, _pole, "points");
        TabStop(host).Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void Right_and_left_arrows_move_the_tab_stop_and_focus_between_the_controls()
    {
        var host = RenderBar();
        var references = ReferencesOf(Bar(host).QuerySelectorAll("button"));

        Press(Segment(host, "navigate"), "ArrowRight");
        TabStop(host).Should().Be("select");
        LastFocusedReference().Should().Be(references["select"]);

        Press(Segment(host, "select"), "ArrowRight");
        TabStop(host).Should().Be("select-caret");
        LastFocusedReference().Should().Be(references["select-caret"]);

        Press(Caret(host, "select"), "ArrowRight");
        TabStop(host).Should().Be("draw");

        Press(Segment(host, "draw"), "ArrowLeft");
        TabStop(host).Should().Be("select-caret");
        LastFocusedReference().Should().Be(references["select-caret"]);
        ModeOf(host).Should().Be("navigate", "arrows only move focus");
        host.Instance.Events.Should().BeEmpty();
    }

    [Fact]
    public void The_arrows_wrap_around_the_bar()
    {
        var host = RenderBar();

        Press(Segment(host, "navigate"), "ArrowLeft");

        TabStop(host).Should().Be("draw-caret");
        Press(Caret(host, "draw"), "ArrowRight");
        TabStop(host).Should().Be("navigate");
    }

    [Fact]
    public void A_disabled_Draw_is_skipped_by_the_arrows()
    {
        var host = RenderBar(disabled: MapDrawDisabledReason.NoPermission);

        Press(Segment(host, "navigate"), "ArrowLeft");

        TabStop(host).Should().Be("select-caret");
    }

    [Fact]
    public void Alt_down_on_Select_opens_its_menu()
    {
        var host = RenderBar();

        Press(Segment(host, "select"), "ArrowDown", alt: true);

        Menu(host, "select").Should().NotBeNull();
        host.Instance.Events.Should().BeEmpty("opening the menu arms nothing");
    }

    [Fact]
    public void Alt_down_on_Draw_opens_its_menu_with_the_search_focused()
    {
        var host = RenderBar();

        Press(Segment(host, "draw"), "ArrowDown", alt: true);

        Menu(host, "draw").Should().NotBeNull();
        LastFocusedReference().Should().Be(host.Find("input.map-draw-search").GetAttribute("blazor:elementReference"));
    }

    [Fact]
    public void Down_on_a_caret_opens_its_menu()
    {
        var host = RenderBar();

        Press(Caret(host, "select"), "ArrowDown");

        Menu(host, "select").Should().NotBeNull();
    }

    [Fact]
    public void Down_from_the_search_box_and_type_ahead_move_through_the_Draw_menu()
    {
        var host = RenderBar();
        Caret(host, "draw").Click();
        var items = host.FindAll(".map-draw-group[data-group=\"points\"] .map-draw-item, .map-draw-group[data-group=\"lines\"] .map-draw-item");
        var references = ReferencesOf(items);
        var first = items[0];

        Press(host.Find("input.map-draw-search"), "ArrowDown");
        LastFocusedReference().Should().Be(references[NameOf(first)], "↓ from the search box goes to the first type");

        Press(host.Find($".map-draw-item[data-type-id=\"{NameOf(first)}\"]"), "w");

        LastFocusedReference().Should().Be(references[_wire.Id.ToString()], "typing a letter goes to the next type it starts");
    }

    [Fact]
    public void Escape_in_a_menu_closes_it_and_returns_focus_to_its_caret()
    {
        var host = RenderBar();
        var references = ReferencesOf(Bar(host).QuerySelectorAll("button"));
        Caret(host, "select").Click();

        Press(Menu(host, "select")!.QuerySelector("[data-tool=\"box\"]")!, "Escape");

        Menu(host, "select").Should().BeNull();
        LastFocusedReference().Should().Be(references["select-caret"]);
        TabStop(host).Should().Be("select-caret");
        host.Instance.Events.Should().BeEmpty();
    }

    [Fact]
    public void Escape_in_a_menu_in_Select_keeps_the_mode_and_the_selection()
    {
        var host = RenderBar(count: 3);
        Segment(host, "select").Click();
        host.Instance.Events.Clear();
        Caret(host, "select").Click();

        Press(Menu(host, "select")!.QuerySelector("[data-tool=\"box\"]")!, "Escape");

        Menu(host, "select").Should().BeNull();
        ModeOf(host).Should().Be("select");
        host.Instance.Events.Should().BeEmpty("Esc in an open menu only closes it");
        Chip(host).Should().NotBeNull();
    }

    // ── Shortcuts ────────────────────────────────────────────────────────────

    [Fact]
    public void The_shortcuts_are_attached_on_first_render_for_this_map()
    {
        var host = RenderBar();

        var attach = JSInterop.Invocations["GeoAssets.mapToolShortcuts.attach"].Should().ContainSingle().Subject;
        attach.Arguments[0].Should().BeOfType<DotNetObjectReference<MapToolBar>>()
            .Which.Value.Should().BeSameAs(Instance(host));
        attach.Arguments[1].Should().Be("geoassets-map");

        host.Render();
        JSInterop.Invocations["GeoAssets.mapToolShortcuts.attach"].Should().ContainSingle("only once");
    }

    [Fact]
    public async Task The_shortcuts_are_detached_when_the_bar_goes()
    {
        RenderBar();

        await DisposeComponentsAsync();

        JSInterop.Invocations["GeoAssets.mapToolShortcuts.detach"].Should().ContainSingle()
            .Which.Arguments.Should().Equal("geoassets-map");
    }

    [Fact]
    public async Task N_returns_to_Navigate_from_Select()
    {
        var host = RenderBar();
        await Segment(host, "select").ClickAsync(new MouseEventArgs());

        await Shortcut(host, "n");

        ModeOf(host).Should().Be("navigate");
        host.Instance.RequestedTools.Last().Should().Be(MapSelectionTool.None);
    }

    [Fact]
    public async Task N_returns_to_Navigate_from_Draw_cancelling_the_drawing()
    {
        var host = RenderBar();
        PickType(host, _pole, "points");
        _map.Reset();

        await Shortcut(host, "n");

        ModeOf(host).Should().Be("navigate");
        _map.Calls.Should().Contain("disable");
        _pending.AssetTypeId.Should().BeNull();
    }

    [Fact]
    public async Task S_arms_the_last_selection_tool_then_cycles_Click_Box_Fence()
    {
        var host = RenderBar();

        await Shortcut(host, "s");
        await Shortcut(host, "s");
        await Shortcut(host, "s");
        await Shortcut(host, "s");

        host.Instance.RequestedTools.Should().Equal(MapSelectionTool.ClickToggle, MapSelectionTool.Box, MapSelectionTool.Fence, MapSelectionTool.ClickToggle);
        ModeOf(host).Should().Be("select");
    }

    [Fact]
    public async Task S_from_Navigate_arms_the_remembered_tool()
    {
        Remember(MapToolPreferences.Default with { LastSelectTool = MapSelectionTool.Box });
        var host = RenderBar();

        await Shortcut(host, "s");

        host.Instance.RequestedTools.Should().Equal(MapSelectionTool.Box);
    }

    [Fact]
    public async Task S_from_Draw_ends_the_drawing_and_arms_the_last_selection_tool()
    {
        var host = RenderBar();
        await Segment(host, "select").ClickAsync(new MouseEventArgs());
        await Context(host)!.QuerySelector(".map-tool-subtool[data-tool=\"fence\"]")!.ClickAsync(new MouseEventArgs());
        PickType(host, _pole, "points");

        await Shortcut(host, "s");

        ModeOf(host).Should().Be("select");
        host.Instance.RequestedTools.Last().Should().Be(MapSelectionTool.Fence);
        _pending.AssetTypeId.Should().BeNull();
        host.Instance.DrawEvents.Last().Should().Be("draw:null");
    }

    [Fact]
    public async Task D_draws_the_last_choice()
    {
        Remember(MapToolPreferences.Default with { LastDrawChoice = new MapDrawChoice(_zone.Id, Core.Models.Geometry.GeometryType.Polygon) });
        var host = RenderBar();

        await Shortcut(host, "d");

        ModeOf(host).Should().Be("draw");
        _map.DrawCalls.Should().Equal("enable:Polygon");
        _pending.AssetTypeId.Should().Be(_zone.Id.ToString());
    }

    [Fact]
    public async Task D_without_a_last_choice_opens_the_Draw_menu()
    {
        var host = RenderBar();

        await Shortcut(host, "d");

        Menu(host, "draw").Should().NotBeNull();
        ModeOf(host).Should().Be("navigate");
    }

    [Theory]
    [InlineData(MapDrawDisabledReason.ReadOnlyEntry)]
    [InlineData(MapDrawDisabledReason.NoWriteAccess)]
    [InlineData(MapDrawDisabledReason.NoPermission)]
    public async Task D_is_ignored_while_Draw_is_disabled(MapDrawDisabledReason reason)
    {
        Remember(MapToolPreferences.Default with { LastDrawChoice = new MapDrawChoice(null, Core.Models.Geometry.GeometryType.Point) });
        var host = RenderBar(disabled: reason);

        await Shortcut(host, "d");

        ModeOf(host).Should().Be("navigate");
        Menu(host, "draw").Should().BeNull();
        _map.DrawCalls.Should().BeEmpty();
        host.Instance.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task Escape_in_Select_without_a_gesture_clears_the_selection_and_returns_to_Navigate()
    {
        var host = RenderBar(count: 7);
        await Segment(host, "select").ClickAsync(new MouseEventArgs());

        await Shortcut(host, "escape", gestureInProgress: false);

        host.Instance.Events.Should().Contain("clear");
        host.Instance.RequestedTools.Last().Should().Be(MapSelectionTool.None);
        ModeOf(host).Should().Be("navigate");
        Chip(host).Should().BeNull();
    }

    [Fact]
    public async Task Escape_in_Select_with_a_gesture_in_progress_only_cancels_it()
    {
        var host = RenderBar(count: 7);
        await Segment(host, "select").ClickAsync(new MouseEventArgs());
        await Context(host)!.QuerySelector(".map-tool-subtool[data-tool=\"box\"]")!.ClickAsync(new MouseEventArgs());

        await Shortcut(host, "escape", gestureInProgress: true);

        host.Instance.Events.Should().NotContain("clear");
        ModeOf(host).Should().Be("navigate");
        host.Instance.RequestedTools.Last().Should().Be(MapSelectionTool.None, "disarming the tool cancels the unfinished box");
        Chip(host)!.QuerySelector(".map-selection-count")!.TextContent.Trim().Should().Be("map.select.count.many(7)");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Escape_in_Draw_cancels_the_drawing_and_keeps_the_selection(bool gestureInProgress)
    {
        var host = RenderBar(count: 3);
        PickType(host, _wire, "lines");
        _map.Reset();

        await Shortcut(host, "escape", gestureInProgress);

        ModeOf(host).Should().Be("navigate");
        _map.Calls.Should().Contain("disable");
        _pending.AssetTypeId.Should().BeNull();
        host.Instance.Events.Should().NotContain("clear");
        Chip(host).Should().NotBeNull();
    }

    [Fact]
    public async Task Escape_in_Navigate_changes_nothing()
    {
        var host = RenderBar(count: 3);

        await Shortcut(host, "escape");

        ModeOf(host).Should().Be("navigate");
        host.Instance.Events.Should().BeEmpty();
        _map.DrawCalls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("x")]
    [InlineData("")]
    public async Task Other_keys_change_nothing(string key)
    {
        var host = RenderBar();

        await Shortcut(host, key);

        ModeOf(host).Should().Be("navigate");
        host.Instance.Events.Should().BeEmpty();
    }

    // ── Live region ──────────────────────────────────────────────────────────

    [Fact]
    public void Mode_changes_are_announced_politely()
    {
        var host = RenderBar();
        var announcer = host.Find(".map-tool-announcer");
        announcer.GetAttribute("role").Should().Be("status");
        announcer.GetAttribute("aria-live").Should().Be("polite");
        announcer.ClassList.Should().Contain("visually-hidden");

        Segment(host, "select").Click();
        Announcement(host).Should().Be("map.tools.announce.select(map.select.click)");

        Context(host)!.QuerySelector(".map-tool-subtool[data-tool=\"fence\"]")!.Click();
        Announcement(host).Should().Be("map.tools.announce.select(map.select.fence)");

        PickType(host, _pole, "points");
        Announcement(host).Should().Be("map.tools.announce.draw(Pole)");

        Segment(host, "navigate").Click();
        Announcement(host).Should().Be("map.tools.announce.navigate");
    }

    [Fact]
    public void An_untyped_drawing_is_announced_by_its_shape()
    {
        var host = RenderBar();

        Caret(host, "draw").Click();
        ShapeItem(host, "line").Click();

        Announcement(host).Should().Be("map.tools.announce.draw(map.draw.line)");
    }

    // ── The host's API ───────────────────────────────────────────────────────

    [Fact]
    public async Task DrawingFinished_returns_to_Navigate_with_nothing_pending()
    {
        var host = RenderBar();
        PickType(host, _pole, "points");

        await host.InvokeAsync(() => Instance(host).DrawingFinishedAsync());

        ModeOf(host).Should().Be("navigate");
        Instance(host).Mode.Should().Be(MapToolMode.Navigate);
        _pending.AssetTypeId.Should().BeNull();
        host.Instance.DrawEvents.Last().Should().Be("draw:null");
        Announcement(host).Should().Be("map.tools.announce.navigate");
        _map.Calls.Should().Contain("snap-clear");
        _map.DrawCalls.Should().NotContain("disable", "Geoman already ended the drawing that just finished");
    }

    [Fact]
    public async Task ReturnToNavigate_ends_a_drawing()
    {
        var host = RenderBar();
        PickType(host, _zone, "polygons");
        _map.Reset();

        await host.InvokeAsync(() => Instance(host).ReturnToNavigateAsync());

        ModeOf(host).Should().Be("navigate");
        _map.Calls.Should().Contain("disable");
        _pending.AssetTypeId.Should().BeNull();
    }

    [Fact]
    public async Task ReturnToNavigate_leaves_Select()
    {
        var host = RenderBar();
        await Segment(host, "select").ClickAsync(new MouseEventArgs());

        await host.InvokeAsync(() => Instance(host).ReturnToNavigateAsync());

        ModeOf(host).Should().Be("navigate");
        host.Instance.RequestedTools.Last().Should().Be(MapSelectionTool.None);
    }
}
