using Bunit;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Components.Map;
using GeoAssets.Shared.Interfaces;
using Microsoft.AspNetCore.Components.Web;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Map;

/// <summary>
/// XD01-687 — the bar's remembered choices (the last selection tool, the last Draw choice, the five recent types) through
/// <see cref="IMapToolPreferenceStore"/>, under the key of the signed-in user and the active entry's tenant.
/// </summary>
public sealed partial class MapToolBarTests
{
    private static readonly string SiloKey = MapToolBarLogic.PreferencesKey("user-1", "coelba.local");
    private static readonly string OtherUserKey = MapToolBarLogic.PreferencesKey("user-2", null);

    private static IEnumerable<string?> RecentIds(IRenderedComponent<MapToolBarHost> host) =>
        host.FindAll(".map-draw-group[data-group=\"recent\"] .map-draw-item").Select(i => i.GetAttribute("data-type-id"));

    private static void Cancel(IRenderedComponent<MapToolBarHost> host) =>
        Context(host)!.QuerySelector(".map-tool-cancel")!.Click();

    [Fact]
    public void The_choices_are_read_once_under_the_key()
    {
        var host = RenderBar();

        Segment(host, "select").Click();
        Segment(host, "navigate").Click();

        _store.Reads.Should().Equal(Key);
    }

    [Fact]
    public void Without_a_key_nothing_is_read_or_stored()
    {
        var host = RenderBar(key: null);

        Segment(host, "select").Click();
        PickType(host, _pole, "points");

        _store.Reads.Should().BeEmpty();
        _store.Writes.Should().BeEmpty();
    }

    [Fact]
    public void A_typed_pick_is_stored_as_the_last_choice_and_first_recent()
    {
        var host = RenderBar();

        PickType(host, _pole, "points");

        var stored = _store.Stored(Key);
        stored.LastDrawChoice.Should().Be(new MapDrawChoice(_pole.Id, GeometryType.Point));
        stored.RecentTypeIds.Should().Equal(_pole.Id);
    }

    [Fact]
    public void An_untyped_pick_is_stored_as_the_last_choice_without_touching_the_recents()
    {
        Remember(MapToolPreferences.Default with { RecentTypeIds = [_wire.Id] });
        var host = RenderBar();

        Caret(host, "draw").Click();
        ShapeItem(host, "polygon").Click();

        var stored = _store.Stored(Key);
        stored.LastDrawChoice.Should().Be(new MapDrawChoice(null, GeometryType.Polygon));
        stored.RecentTypeIds.Should().Equal(_wire.Id);
    }

    [Fact]
    public void A_sub_tool_change_is_stored()
    {
        var host = RenderBar();
        Segment(host, "select").Click();

        Context(host)!.QuerySelector(".map-tool-subtool[data-tool=\"fence\"]")!.Click();

        _store.Stored(Key).LastSelectTool.Should().Be(MapSelectionTool.Fence);
    }

    [Fact]
    public async Task A_tool_cycled_with_S_is_stored()
    {
        var host = RenderBar();

        await Shortcut(host, "s");
        await Shortcut(host, "s");

        _store.Stored(Key).LastSelectTool.Should().Be(MapSelectionTool.Box);
    }

    [Fact]
    public void Picking_again_moves_a_type_to_the_front_without_a_duplicate()
    {
        var host = RenderBar();

        PickType(host, _pole, "points");
        Cancel(host);
        PickType(host, _wire, "lines");
        Cancel(host);
        PickType(host, _pole, "points");

        _store.Stored(Key).RecentTypeIds.Should().Equal(_pole.Id, _wire.Id);
    }

    [Fact]
    public void At_most_five_recent_types_are_kept()
    {
        var types = Enumerable.Range(1, 6).Select(i => new AssetType { Name = $"Kind {i}", AllowedGeometryType = GeometryType.Point }).ToList();
        foreach (var type in types) _repo.AddAssetType(type);
        var host = RenderBar();

        foreach (var type in types)
        {
            PickType(host, type, "points");
            Cancel(host);
        }

        _store.Stored(Key).RecentTypeIds.Should().Equal(types.AsEnumerable().Reverse().Take(5).Select(t => t.Id));
        Caret(host, "draw").Click();
        RecentIds(host).Should().HaveCount(5);
    }

    [Fact]
    public async Task Recents_and_the_last_sub_tools_survive_a_new_bar()
    {
        var first = RenderBar();
        PickType(first, _pole, "points");
        Cancel(first);
        PickType(first, _wire, "lines");
        Cancel(first);
        await Segment(first, "select").ClickAsync(new MouseEventArgs());
        await Context(first)!.QuerySelector(".map-tool-subtool[data-tool=\"box\"]")!.ClickAsync(new MouseEventArgs());
        await DisposeComponentsAsync();
        _map.Reset();

        var second = RenderBar();

        await Caret(second, "draw").ClickAsync(new MouseEventArgs());
        RecentIds(second).Should().Equal(_wire.Id.ToString(), _pole.Id.ToString());
        await Caret(second, "draw").ClickAsync(new MouseEventArgs());
        await Segment(second, "select").ClickAsync(new MouseEventArgs());
        second.Instance.RequestedTools.Should().Equal(MapSelectionTool.Box);
        await Segment(second, "draw").ClickAsync(new MouseEventArgs());
        _map.DrawCalls.Should().Equal("enable:LineString");
        _pending.AssetTypeId.Should().Be(_wire.Id.ToString());
    }

    [Fact]
    public void A_deleted_type_is_dropped_from_the_stored_recents_on_the_next_pick()
    {
        Remember(MapToolPreferences.Default with { RecentTypeIds = [_pole.Id, _wire.Id] });
        _repo.DeleteAssetType(_pole.Id);
        var host = RenderBar();

        Caret(host, "draw").Click();
        RecentIds(host).Should().Equal(_wire.Id.ToString());
        TypeItem(host, "polygons", _zone).Click();

        _store.Stored(Key).RecentTypeIds.Should().Equal(_zone.Id, _wire.Id);
    }

    [Fact]
    public void Each_user_and_tenant_keeps_its_own_choices()
    {
        Remember(new MapToolPreferences(MapSelectionTool.Fence, null, [_zone.Id]), SiloKey);
        var kernel = RenderBar();
        PickType(kernel, _pole, "points");

        var silo = RenderBar(key: SiloKey);
        Caret(silo, "draw").Click();
        RecentIds(silo).Should().Equal(_zone.Id.ToString());
        Segment(silo, "select").Click();
        silo.Instance.RequestedTools.Should().Equal(MapSelectionTool.Fence);

        var otherUser = RenderBar(key: OtherUserKey);
        Caret(otherUser, "draw").Click();
        RecentIds(otherUser).Should().BeEmpty();

        _store.Stored(Key).RecentTypeIds.Should().Equal(_pole.Id);
        _store.Stored(SiloKey).RecentTypeIds.Should().Equal(_zone.Id);
        _store.Values.Should().NotContainKey(OtherUserKey);
    }

    [Fact]
    public void A_new_key_when_the_active_entry_changes_is_read_and_used()
    {
        Remember(new MapToolPreferences(MapSelectionTool.Fence, null, [_zone.Id]), SiloKey);
        var host = RenderBar();

        host.Render(p => p.Add(h => h.PreferencesKey, SiloKey));

        _store.Reads.Should().Equal(Key, SiloKey);
        Caret(host, "draw").Click();
        RecentIds(host).Should().Equal(_zone.Id.ToString());
        TypeItem(host, "points", _pole).Click();
        _store.Stored(SiloKey).RecentTypeIds.Should().Equal(_pole.Id, _zone.Id);
        _store.Values.Should().NotContainKey(Key, "the kernel's choices are not written with the silo's");
    }

    [Fact]
    public void Unreadable_stored_choices_read_as_the_defaults()
    {
        _store.Values[Key] = "{ not json";
        var host = RenderBar();

        Segment(host, "select").Click();
        Segment(host, "navigate").Click();
        Segment(host, "draw").Click();

        host.Instance.RequestedTools.First().Should().Be(MapSelectionTool.ClickToggle);
        Menu(host, "draw").Should().NotBeNull("no last Draw choice");
    }
}
