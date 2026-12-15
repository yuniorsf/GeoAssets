using FluentAssertions;
using GeoAssets.Shared.Components.Map;
using GeoAssets.Shared.Interfaces;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Map;

/// <summary>
/// XD01-687 — <see cref="MapToolBarLogic"/>, the map tool bar's pure decisions: the S shortcut's cycle, the selection
/// chip's count/notice keys and Create order rule (moved from the removed <c>SelectionToolbar</c>, their cases ported from
/// <c>SelectionToolbarTests</c>), the five remembered recent types, the per-user, per-tenant preferences key, and why Draw
/// is disabled on the active entry.
/// </summary>
public sealed class MapToolBarLogicTests
{
    // ── CycleSelectTool ──────────────────────────────────────────────────────

    [Theory]
    [InlineData(MapSelectionTool.None, MapSelectionTool.ClickToggle)]
    [InlineData(MapSelectionTool.ClickToggle, MapSelectionTool.Box)]
    [InlineData(MapSelectionTool.Box, MapSelectionTool.Fence)]
    [InlineData(MapSelectionTool.Fence, MapSelectionTool.ClickToggle)]
    public void CycleSelectTool_GoesClickBoxFenceAndRoundAgain(MapSelectionTool current, MapSelectionTool expected) =>
        MapToolBarLogic.CycleSelectTool(current).Should().Be(expected);

    [Fact]
    public void CycleSelectTool_ThreeStepsFromAnyTool_ComeBackToIt()
    {
        foreach (var tool in new[] { MapSelectionTool.ClickToggle, MapSelectionTool.Box, MapSelectionTool.Fence })
        {
            var next = MapToolBarLogic.CycleSelectTool(MapToolBarLogic.CycleSelectTool(MapToolBarLogic.CycleSelectTool(tool)));
            next.Should().Be(tool);
        }
    }

    // ── Selection chip (moved from SelectionToolbar) ─────────────────────────

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, false, true)]
    [InlineData(1, true, false)]
    [InlineData(0, true, false)]
    [InlineData(10_000, false, true)]
    public void CanCreateOrder_OnceSomethingIsSelected_AndNothingIsResolving(int count, bool busy, bool expected) =>
        MapToolBarLogic.CanCreateOrder(count, busy).Should().Be(expected);

    [Theory]
    [InlineData(-1, "map.select.count.none")]
    [InlineData(0, "map.select.count.none")]
    [InlineData(1, "map.select.count.one")]
    [InlineData(2, "map.select.count.many")]
    [InlineData(10_000, "map.select.count.many")]
    public void CountKey_PicksTheNoneOneOrManyForm(int count, string expected) =>
        MapToolBarLogic.CountKey(count).Should().Be(expected);

    [Theory]
    [InlineData(MapSelectionNoticeKind.Overflow, "map.select.notice.overflow")]
    [InlineData(MapSelectionNoticeKind.TooLarge, "map.select.notice.tooLarge")]
    [InlineData(MapSelectionNoticeKind.InvalidArea, "map.select.notice.invalidArea")]
    [InlineData(MapSelectionNoticeKind.Unsupported, "map.select.notice.unsupported")]
    [InlineData(MapSelectionNoticeKind.Failed, "map.select.notice.failed")]
    [InlineData((MapSelectionNoticeKind)99, "map.select.notice.failed")]
    public void NoticeKey_MapsEveryKind_AndFallsBackToTheGenericFailure(MapSelectionNoticeKind kind, string expected) =>
        MapToolBarLogic.NoticeKey(kind).Should().Be(expected);

    [Fact]
    public void Notice_OnlyOverflowIsNotAnError()
    {
        new MapSelectionNotice(MapSelectionNoticeKind.Overflow, 3, 10).IsError.Should().BeFalse();
        Enum.GetValues<MapSelectionNoticeKind>().Where(k => k != MapSelectionNoticeKind.Overflow)
            .Should().OnlyContain(k => new MapSelectionNotice(k, 0, 0).IsError);
    }

    // ── PushRecent ───────────────────────────────────────────────────────────

    private static readonly Guid[] _ids = [.. Enumerable.Range(0, 8).Select(_ => Guid.NewGuid())];

    [Fact]
    public void PushRecent_OnNoRecents_IsThatType()
    {
        MapToolBarLogic.PushRecent([], _ids[0]).Should().Equal(_ids[0]);
    }

    [Fact]
    public void PushRecent_PutsTheNewTypeFirst()
    {
        MapToolBarLogic.PushRecent([_ids[0], _ids[1]], _ids[2]).Should().Equal(_ids[2], _ids[0], _ids[1]);
    }

    [Fact]
    public void PushRecent_ARecentTypeMovesToTheFront_WithoutADuplicate()
    {
        MapToolBarLogic.PushRecent([_ids[0], _ids[1], _ids[2]], _ids[2]).Should().Equal(_ids[2], _ids[0], _ids[1]);
    }

    [Fact]
    public void PushRecent_TheFirstTypeAgain_ChangesNothing()
    {
        MapToolBarLogic.PushRecent([_ids[0], _ids[1]], _ids[0]).Should().Equal(_ids[0], _ids[1]);
    }

    [Fact]
    public void PushRecent_KeepsFiveByDefault_DroppingTheOldest()
    {
        var full = _ids.Take(5).ToArray();

        MapToolBarLogic.PushRecent(full, _ids[5]).Should().Equal(_ids[5], _ids[0], _ids[1], _ids[2], _ids[3]);
    }

    [Fact]
    public void PushRecent_TrimsAnOverlongList_ToTheCap()
    {
        MapToolBarLogic.PushRecent(_ids.Take(7).ToArray(), _ids[7]).Should().HaveCount(5).And.StartWith(_ids[7]);
    }

    [Fact]
    public void PushRecent_HonoursAnotherCap()
    {
        MapToolBarLogic.PushRecent([_ids[0], _ids[1], _ids[2]], _ids[3], max: 2).Should().Equal(_ids[3], _ids[0]);
    }

    [Fact]
    public void PushRecent_LeavesTheGivenListAlone()
    {
        var recent = new List<Guid> { _ids[0], _ids[1] };

        _ = MapToolBarLogic.PushRecent(recent, _ids[2]);

        recent.Should().Equal(_ids[0], _ids[1]);
    }

    // ── PreferencesKey ───────────────────────────────────────────────────────

    [Theory]
    [InlineData("user-1", null, "geoassets.mapTools.user-1.kernel")]
    [InlineData("user-1", "coelba.local", "geoassets.mapTools.user-1.coelba.local")]
    [InlineData("user-1", "COELBA.Local", "geoassets.mapTools.user-1.coelba.local")]
    [InlineData(null, null, "geoassets.mapTools.anonymous.kernel")]
    [InlineData(null, "cemar.local", "geoassets.mapTools.anonymous.cemar.local")]
    public void PreferencesKey_IsScopedToTheUserAndTheTenant(string? userId, string? tenantDomain, string expected) =>
        MapToolBarLogic.PreferencesKey(userId, tenantDomain).Should().Be(expected);

    [Fact]
    public void PreferencesKey_KeepsUsersAndTenantsApart()
    {
        var keys = new[]
        {
            MapToolBarLogic.PreferencesKey("user-1", null),
            MapToolBarLogic.PreferencesKey("user-2", null),
            MapToolBarLogic.PreferencesKey("user-1", "coelba.local"),
            MapToolBarLogic.PreferencesKey("user-1", "cemar.local"),
            MapToolBarLogic.PreferencesKey(null, null),
        };

        keys.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void PreferencesKey_TheSameSiloInAnyCase_IsOneKey() =>
        MapToolBarLogic.PreferencesKey("u", "Cemar.Local").Should().Be(MapToolBarLogic.PreferencesKey("u", "cemar.local"));

    // ── DrawDisabledReason / DrawDisabledKey ─────────────────────────────────

    [Theory]
    [InlineData(true, true, true, null)]
    [InlineData(false, false, true, MapDrawDisabledReason.NoWriteAccess)]
    [InlineData(false, false, false, MapDrawDisabledReason.NoWriteAccess)]
    [InlineData(false, true, true, MapDrawDisabledReason.NoWriteAccess)]
    [InlineData(false, true, false, MapDrawDisabledReason.NoWriteAccess)]
    [InlineData(true, false, true, MapDrawDisabledReason.ReadOnlyEntry)]
    [InlineData(true, false, false, MapDrawDisabledReason.ReadOnlyEntry)]
    [InlineData(true, true, false, MapDrawDisabledReason.NoPermission)]
    public void DrawDisabledReason_WriteAccess_ThenReadOnlyEntry_ThenPermission(
        bool canEdit, bool interactiveEditing, bool hasEditPermission, MapDrawDisabledReason? expected) =>
        MapToolBarLogic.DrawDisabledReason(canEdit, interactiveEditing, hasEditPermission).Should().Be(expected);

    [Theory]
    [InlineData(MapDrawDisabledReason.ReadOnlyEntry, "map.tools.draw.disabled.readOnlyEntry")]
    [InlineData(MapDrawDisabledReason.NoWriteAccess, "map.tools.draw.disabled.noWriteAccess")]
    [InlineData(MapDrawDisabledReason.NoPermission, "map.tools.draw.disabled.noPermission")]
    public void DrawDisabledKey_NamesEachReason(MapDrawDisabledReason reason, string expected) =>
        MapToolBarLogic.DrawDisabledKey(reason).Should().Be(expected);
}
