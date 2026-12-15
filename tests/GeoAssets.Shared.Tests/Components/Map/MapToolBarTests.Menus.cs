using Bunit;
using FluentAssertions;
using GeoAssets.Shared.Components.Map;
using GeoAssets.Shared.Interfaces;
using Microsoft.AspNetCore.Components.Web;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Map;

/// <summary>XD01-687 — the Draw menu, the selection chip, the notices and Draw on a read-only entry.</summary>
public sealed partial class MapToolBarTests
{
    private static IEnumerable<string?> Groups(IRenderedComponent<MapToolBarHost> host) =>
        host.FindAll(".map-tool-menu[data-menu=\"draw\"] .map-draw-group").Select(g => g.GetAttribute("data-group"));

    private static IEnumerable<string> ItemNames(IRenderedComponent<MapToolBarHost> host, string group) =>
        host.FindAll($".map-draw-group[data-group=\"{group}\"] .map-draw-item .map-draw-item-name").Select(i => i.TextContent.Trim());

    // ── Draw menu ────────────────────────────────────────────────────────────

    [Fact]
    public void The_Draw_menu_focuses_its_search_box_when_it_opens()
    {
        var host = RenderBar();

        Caret(host, "draw").Click();

        var menu = Menu(host, "draw")!;
        menu.GetAttribute("role").Should().Be("menu");
        menu.ClassList.Should().Contain("map-draw-menu");
        var search = host.Find("input.map-draw-search");
        search.GetAttribute("placeholder").Should().Be("draw.typeSearch");
        JSInterop.VerifyFocusAsyncInvoke().Arguments[0].ShouldBeElementReferenceTo(search);
        Caret(host, "draw").GetAttribute("aria-expanded").Should().Be("true");
    }

    [Fact]
    public void The_Draw_menu_groups_types_by_geometry_then_any_geometry_then_Without_type()
    {
        var host = RenderBar();

        Caret(host, "draw").Click();

        Groups(host).Should().Equal("points", "lines", "polygons", "any", "untyped");
        host.FindAll(".map-draw-group[data-group=\"points\"] .map-draw-item").Select(i => i.GetAttribute("data-type-id"))
            .Should().Contain([_pole.Id.ToString(), _transformer.Id.ToString()]);
        host.FindAll(".map-draw-group[data-group=\"lines\"] .map-draw-item").Select(i => i.GetAttribute("data-type-id"))
            .Should().Contain(_wire.Id.ToString());
        host.FindAll(".map-draw-group[data-group=\"polygons\"] .map-draw-item").Select(i => i.GetAttribute("data-type-id"))
            .Should().Contain(_zone.Id.ToString());
        host.FindAll(".map-draw-group[data-group=\"untyped\"] .map-draw-item").Select(i => i.GetAttribute("data-geometry"))
            .Should().Equal("point", "line", "polygon");
    }

    [Fact]
    public void Each_type_shows_its_legend_swatch()
    {
        var host = RenderBar();

        Caret(host, "draw").Click();

        TypeItem(host, "points", _pole).QuerySelector("svg").Should().NotBeNull("each type carries its legend swatch");
    }

    [Fact]
    public void Types_without_a_fixed_geometry_are_shown_disabled_with_the_any_geometry_hint()
    {
        var host = RenderBar();

        Caret(host, "draw").Click();

        var item = TypeItem(host, "any", _generic);
        item.HasAttribute("disabled").Should().BeTrue();
        item.GetAttribute("title").Should().Be("draw.anyGeometryHint");
        host.FindAll(".map-draw-group[data-group=\"any\"] .map-draw-item").Should().OnlyContain(i => i.HasAttribute("disabled"));
    }

    [Fact]
    public void Recent_types_come_first_in_the_order_they_were_drawn()
    {
        Remember(MapToolPreferences.Default with { RecentTypeIds = [_zone.Id, _pole.Id] });
        var host = RenderBar();

        Caret(host, "draw").Click();

        Groups(host).First().Should().Be("recent");
        host.FindAll(".map-draw-group[data-group=\"recent\"] .map-draw-item").Select(i => i.GetAttribute("data-type-id"))
            .Should().Equal(_zone.Id.ToString(), _pole.Id.ToString());
    }

    [Fact]
    public void A_deleted_type_disappears_from_the_recents()
    {
        Remember(MapToolPreferences.Default with { RecentTypeIds = [Guid.NewGuid(), _pole.Id] });
        var host = RenderBar();

        Caret(host, "draw").Click();

        host.FindAll(".map-draw-group[data-group=\"recent\"] .map-draw-item").Select(i => i.GetAttribute("data-type-id"))
            .Should().Equal(_pole.Id.ToString());
    }

    [Fact]
    public void No_recent_group_before_anything_was_drawn()
    {
        var host = RenderBar();

        Caret(host, "draw").Click();

        Groups(host).Should().NotContain("recent");
    }

    [Fact]
    public void The_search_filters_every_group()
    {
        Remember(MapToolPreferences.Default with { RecentTypeIds = [_zone.Id, _pole.Id] });
        var host = RenderBar();
        Caret(host, "draw").Click();

        host.Find("input.map-draw-search").Input("zo");

        Groups(host).Should().Equal("recent", "polygons");
        ItemNames(host, "recent").Should().Equal("Zone");
        ItemNames(host, "polygons").Should().Equal("Zone");
    }

    [Fact]
    public void The_search_finds_the_untyped_shapes_by_name()
    {
        var host = RenderBar();
        Caret(host, "draw").Click();

        host.Find("input.map-draw-search").Input("poly");

        host.FindAll(".map-draw-group[data-group=\"untyped\"] .map-draw-item").Select(i => i.GetAttribute("data-geometry")).Should().Equal("polygon");
    }

    [Fact]
    public void The_search_filters_the_any_geometry_types_too()
    {
        var host = RenderBar();
        Caret(host, "draw").Click();

        host.Find("input.map-draw-search").Input("gene");

        Groups(host).Should().Equal("any");
    }

    [Fact]
    public void Picking_a_recent_type_arms_it()
    {
        Remember(MapToolPreferences.Default with { RecentTypeIds = [_wire.Id] });
        var host = RenderBar();
        Caret(host, "draw").Click();

        TypeItem(host, "recent", _wire).Click();

        _pending.AssetTypeId.Should().Be(_wire.Id.ToString());
        _map.DrawCalls.Should().Equal("enable:LineString");
        Menu(host, "draw").Should().BeNull();
    }

    [Fact]
    public void The_caret_toggles_the_menu_closed_again_without_drawing()
    {
        var host = RenderBar();

        Caret(host, "draw").Click();
        Caret(host, "draw").Click();

        Menu(host, "draw").Should().BeNull();
        _map.DrawCalls.Should().BeEmpty();
        ModeOf(host).Should().Be("navigate");
    }

    [Fact]
    public void Escape_in_the_search_box_closes_the_menu()
    {
        var host = RenderBar();
        Caret(host, "draw").Click();

        host.Find("input.map-draw-search").KeyDown(new KeyboardEventArgs { Key = "Escape" });

        Menu(host, "draw").Should().BeNull();
        _map.DrawCalls.Should().BeEmpty();
    }

    [Fact]
    public void Enter_in_the_search_box_arms_the_first_match()
    {
        var host = RenderBar();
        Caret(host, "draw").Click();
        var search = host.Find("input.map-draw-search");
        search.Input("wir");

        host.Find("input.map-draw-search").KeyDown(new KeyboardEventArgs { Key = "Enter" });

        _pending.AssetTypeId.Should().Be(_wire.Id.ToString());
        _map.DrawCalls.Should().Equal("enable:LineString");
    }

    [Fact]
    public void Opening_one_menu_closes_the_other()
    {
        var host = RenderBar();
        Caret(host, "select").Click();

        Caret(host, "draw").Click();

        Menu(host, "select").Should().BeNull();
        Menu(host, "draw").Should().NotBeNull();
    }

    // ── Selection chip ───────────────────────────────────────────────────────

    [Fact]
    public void Without_a_selection_there_is_no_chip()
    {
        var host = RenderBar(count: 0);

        Chip(host).Should().BeNull();
    }

    [Fact]
    public void The_chip_shows_the_count_Clear_and_Create_order()
    {
        var host = RenderBar(count: 12);

        var chip = Chip(host)!;
        var count = chip.QuerySelector(".map-selection-count")!;
        count.TextContent.Trim().Should().Be("map.select.count.many(12)");
        count.GetAttribute("role").Should().Be("status");
        count.GetAttribute("aria-live").Should().Be("polite");
        chip.QuerySelector(".map-selection-clear")!.HasAttribute("disabled").Should().BeFalse();
        chip.QuerySelector(".map-selection-order")!.HasAttribute("disabled").Should().BeFalse();
    }

    [Fact]
    public void One_selected_feature_uses_the_singular_count()
    {
        var host = RenderBar(count: 1);

        Chip(host)!.QuerySelector(".map-selection-count")!.TextContent.Trim().Should().Be("map.select.count.one(1)");
    }

    [Fact]
    public void The_chip_is_visible_in_every_mode_and_switching_modes_keeps_the_set()
    {
        var host = RenderBar(count: 4);
        Chip(host).Should().NotBeNull("Navigate");

        Segment(host, "select").Click();
        Chip(host).Should().NotBeNull("Select");

        PickType(host, _pole, "points");
        Chip(host).Should().NotBeNull("Draw");

        Segment(host, "navigate").Click();
        Chip(host).Should().NotBeNull("back in Navigate");

        host.Instance.Events.Should().NotContain("clear");
        host.Instance.Count.Should().Be(4);
        Chip(host)!.QuerySelector(".map-selection-count")!.TextContent.Trim().Should().Be("map.select.count.many(4)");
    }

    [Fact]
    public void Clear_empties_the_selection()
    {
        var host = RenderBar(count: 3);

        Chip(host)!.QuerySelector(".map-selection-clear")!.Click();

        host.Instance.Events.Should().Equal("clear");
        Chip(host).Should().BeNull();
    }

    [Fact]
    public void Create_order_asks_the_host()
    {
        var host = RenderBar(count: 3);

        Chip(host)!.QuerySelector(".map-selection-order")!.Click();

        host.Instance.Events.Should().Equal("order");
    }

    [Fact]
    public void Create_order_is_offered_only_when_the_host_handles_it()
    {
        var host = RenderBar(count: 3, createOrder: false);

        Chip(host)!.QuerySelector(".map-selection-order").Should().BeNull();
        Chip(host)!.QuerySelector(".map-selection-clear").Should().NotBeNull();
    }

    [Fact]
    public void While_resolving_the_chip_shows_the_spinner_and_Create_order_waits()
    {
        var host = RenderBar(count: 2, busy: true);

        var chip = Chip(host)!;
        chip.QuerySelector(".map-selection-count")!.TextContent.Should().Contain("map.select.resolving");
        chip.QuerySelector(".spinner-border").Should().NotBeNull();
        chip.QuerySelector(".map-selection-order")!.HasAttribute("disabled").Should().BeTrue();
    }

    [Fact]
    public void A_first_gesture_still_resolving_shows_the_chip_with_nothing_selected_yet()
    {
        var host = RenderBar(count: 0, busy: true);

        var chip = Chip(host)!;
        chip.QuerySelector(".map-selection-count")!.TextContent.Should().Contain("map.select.resolving");
        chip.QuerySelector(".map-selection-order")!.HasAttribute("disabled").Should().BeTrue();
    }

    [Fact]
    public async Task The_chip_appears_once_a_gesture_selects_something()
    {
        var host = RenderBar();
        await Segment(host, "select").ClickAsync(new MouseEventArgs());

        await host.InvokeAsync(() => host.Instance.SetSelection(5));

        Chip(host)!.QuerySelector(".map-selection-count")!.TextContent.Trim().Should().Be("map.select.count.many(5)");
    }

    // ── Notices ──────────────────────────────────────────────────────────────

    [Fact]
    public void A_failed_gesture_shows_its_error_notice_until_dismissed()
    {
        var host = RenderBar(notice: new MapSelectionNotice(MapSelectionNoticeKind.TooLarge, 20_000, 10_000));

        var notice = host.Find(".selection-notice");
        notice.ClassList.Should().Contain("selection-notice-error");
        notice.TextContent.Should().Contain("map.select.notice.tooLarge(20000|10000)");

        notice.QuerySelector(".btn-close")!.Click();

        host.Instance.Events.Should().Equal("dismiss");
        host.FindAll(".selection-notice").Should().BeEmpty();
    }

    [Fact]
    public void An_overflow_is_a_warning()
    {
        var host = RenderBar(count: 10, notice: new MapSelectionNotice(MapSelectionNoticeKind.Overflow, 12, 10));

        var notice = host.Find(".selection-notice");
        notice.ClassList.Should().Contain("selection-notice-warning").And.NotContain("selection-notice-error");
        notice.TextContent.Should().Contain("map.select.notice.overflow(12|10)");
    }

    // ── Read-only entries ────────────────────────────────────────────────────

    [Theory]
    [InlineData(MapDrawDisabledReason.ReadOnlyEntry, "map.tools.draw.disabled.readOnlyEntry")]
    [InlineData(MapDrawDisabledReason.NoWriteAccess, "map.tools.draw.disabled.noWriteAccess")]
    [InlineData(MapDrawDisabledReason.NoPermission, "map.tools.draw.disabled.noPermission")]
    public void On_a_read_only_entry_Draw_stays_in_place_disabled_with_its_reason(MapDrawDisabledReason reason, string reasonKey)
    {
        var host = RenderBar(disabled: reason);

        var draw = Segment(host, "draw");
        draw.HasAttribute("disabled").Should().BeTrue();
        draw.GetAttribute("title").Should().Be(reasonKey);
        draw.GetAttribute("aria-description").Should().Be(reasonKey);
        var caret = Caret(host, "draw");
        caret.HasAttribute("disabled").Should().BeTrue();
        caret.GetAttribute("title").Should().Be(reasonKey);
        Segment(host, "navigate").HasAttribute("disabled").Should().BeFalse();
        Segment(host, "select").HasAttribute("disabled").Should().BeFalse();
    }

    [Fact]
    public void Draw_allowed_has_no_reason()
    {
        var host = RenderBar();

        var draw = Segment(host, "draw");
        draw.HasAttribute("disabled").Should().BeFalse();
        draw.HasAttribute("aria-description").Should().BeFalse();
        draw.GetAttribute("title").Should().Be("map.tools.shortcut(map.tools.draw|D)");
    }

    [Theory]
    [InlineData(MapDrawDisabledReason.ReadOnlyEntry)]
    [InlineData(MapDrawDisabledReason.NoWriteAccess)]
    [InlineData(MapDrawDisabledReason.NoPermission)]
    public void An_armed_Draw_falls_back_to_Navigate_when_the_entry_becomes_read_only(MapDrawDisabledReason reason)
    {
        var host = RenderBar();
        PickType(host, _pole, "points");
        _map.Reset();

        host.Render(p => p.Add(h => h.DrawDisabledReason, reason));

        ModeOf(host).Should().Be("navigate");
        _map.Calls.Should().Contain("disable");
        _pending.AssetTypeId.Should().BeNull();
        host.Instance.DrawEvents.Last().Should().Be("draw:null");
        Context(host).Should().BeNull();
    }

    [Fact]
    public void An_open_Draw_menu_closes_when_the_entry_becomes_read_only()
    {
        var host = RenderBar();
        Caret(host, "draw").Click();

        host.Render(p => p.Add(h => h.DrawDisabledReason, MapDrawDisabledReason.NoWriteAccess));

        Menu(host, "draw").Should().BeNull();
    }

    [Fact]
    public void Select_keeps_working_on_a_read_only_entry()
    {
        var host = RenderBar(disabled: MapDrawDisabledReason.ReadOnlyEntry, count: 2);
        Segment(host, "select").Click();

        ModeOf(host).Should().Be("select");
        host.Instance.RequestedTools.Should().Equal(MapSelectionTool.ClickToggle);
        Chip(host).Should().NotBeNull();
    }

    [Fact]
    public void Draw_comes_back_when_the_entry_may_be_edited_again()
    {
        var host = RenderBar(disabled: MapDrawDisabledReason.NoWriteAccess);

        host.Render(p => p.Add(h => h.DrawDisabledReason, (MapDrawDisabledReason?)null));

        Segment(host, "draw").HasAttribute("disabled").Should().BeFalse();
        Caret(host, "draw").Click();
        TypeItem(host, "points", _pole).Click();
        ModeOf(host).Should().Be("draw");
    }
}
