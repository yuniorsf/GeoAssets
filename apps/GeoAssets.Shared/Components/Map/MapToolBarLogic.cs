using GeoAssets.Shared.Interfaces;

namespace GeoAssets.Shared.Components.Map;

/// <summary>The pure decisions of the map tool bar (XD01-687), unit-testable without rendering.</summary>
public static class MapToolBarLogic
{
    /// <summary>The prefix of the keys the bar's remembered choices are stored under.</summary>
    public const string PreferencesKeyPrefix = "geoassets.mapTools.";

    /// <summary>The selection tool the S shortcut arms next: Click → Box → Fence → Click; from none, Click.</summary>
    public static MapSelectionTool CycleSelectTool(MapSelectionTool current) => current switch
    {
        MapSelectionTool.ClickToggle => MapSelectionTool.Box,
        MapSelectionTool.Box => MapSelectionTool.Fence,
        _ => MapSelectionTool.ClickToggle
    };

    /// <summary>An order can be created from the selection once something is selected and no gesture is still resolving.</summary>
    public static bool CanCreateOrder(int count, bool busy) => count > 0 && !busy;

    /// <summary>The localization key for the selected count (formatted with the count).</summary>
    public static string CountKey(int count) => count switch
    {
        <= 0 => "map.select.count.none",
        1 => "map.select.count.one",
        _ => "map.select.count.many"
    };

    /// <summary>The localization key for a notice (formatted with its count and limit).</summary>
    public static string NoticeKey(MapSelectionNoticeKind kind) => kind switch
    {
        MapSelectionNoticeKind.Overflow => "map.select.notice.overflow",
        MapSelectionNoticeKind.TooLarge => "map.select.notice.tooLarge",
        MapSelectionNoticeKind.InvalidArea => "map.select.notice.invalidArea",
        MapSelectionNoticeKind.Unsupported => "map.select.notice.unsupported",
        _ => "map.select.notice.failed"
    };

    /// <summary><paramref name="typeId"/> first, then the rest of <paramref name="recent"/> without it, at most <paramref name="max"/>.</summary>
    public static IReadOnlyList<Guid> PushRecent(IReadOnlyList<Guid> recent, Guid typeId, int max = MapDrawTypes.MaxRecent)
    {
        ArgumentNullException.ThrowIfNull(recent);
        return [.. new[] { typeId }.Concat(recent.Where(id => id != typeId)).Distinct().Take(Math.Max(max, 0))];
    }

    /// <summary>
    /// The key the bar's remembered choices are stored under: per signed-in user (<paramref name="userId"/>, <c>null</c> =
    /// anonymous) and per active entry's tenant (<paramref name="tenantDomain"/>, <c>null</c> = the kernel, else a silo).
    /// </summary>
    public static string PreferencesKey(string? userId, string? tenantDomain) =>
        PreferencesKeyPrefix + (userId ?? "anonymous") + "." + (tenantDomain is null ? "kernel" : LowerInvariant(tenantDomain));

    /// <summary>A host name in lower case, as tenant domains are compared ignoring case.</summary>
    private static string LowerInvariant(string value) =>
        string.Create(value.Length, value, static (span, source) => source.AsSpan().ToLowerInvariant(span));

    /// <summary>
    /// Why Draw is disabled on the active entry, or <c>null</c> when it is allowed: a silo without write access first
    /// (<c>FeatureEditing.CanEdit</c> — such a silo also declares no interactive editing, and the write access is the more
    /// precise reason), then an entry without interactive editing (WMS, WFS, an offline pack), then a caller without
    /// <c>features:edit</c>.
    /// </summary>
    public static MapDrawDisabledReason? DrawDisabledReason(bool canEdit, bool interactiveEditing, bool hasEditPermission)
    {
        if (!canEdit) return MapDrawDisabledReason.NoWriteAccess;
        if (!interactiveEditing) return MapDrawDisabledReason.ReadOnlyEntry;
        return hasEditPermission ? null : MapDrawDisabledReason.NoPermission;
    }

    /// <summary>The localization key of <paramref name="reason"/>.</summary>
    public static string DrawDisabledKey(MapDrawDisabledReason reason) => reason switch
    {
        MapDrawDisabledReason.ReadOnlyEntry => "map.tools.draw.disabled.readOnlyEntry",
        MapDrawDisabledReason.NoWriteAccess => "map.tools.draw.disabled.noWriteAccess",
        _ => "map.tools.draw.disabled.noPermission"
    };
}
