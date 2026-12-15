using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Interfaces;
using GeoAssets.Shared.Services.LayerLegend;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace GeoAssets.Shared.Components.Map;

/// <summary>
/// The map's one tool bar (XD01-687), top centre: a mode switcher — Navigate | Select ▾ | Draw ▾, the last two split buttons
/// whose main part arms the last sub-tool and whose caret opens its menu — a context strip with the active mode's options
/// (Select: Click / Box / Fence; Draw: the chosen type, its shape, a hint and Cancel) and, whenever something is selected,
/// a chip with the count, Clear and Create order. The map starts in Navigate; Escape (and N) return to it, S cycles the
/// selection tools, D draws the last choice. The last selection tool, the last Draw choice and the recently drawn types are
/// remembered per device, user and tenant (<see cref="PreferencesKey"/>, <see cref="IMapToolPreferenceStore"/>).
/// It owns the drawing (<see cref="IPendingDrawTypeState"/>, the snap scope, <see cref="IMapInterop.EnableDrawModeAsync"/>);
/// the selection tool is armed by its host (<see cref="OnSelectionToolRequested"/>).
/// </summary>
public sealed partial class MapToolBar : IAsyncDisposable
{
    private const string MenuSelect = "select";
    private const string MenuDraw = "draw";
    private const string SearchRefId = "draw-search";
    private const string NavigateId = "navigate";
    private const string SelectId = "select";
    private const string SelectCaretId = "select-caret";
    private const string DrawId = "draw";
    private const string DrawCaretId = "draw-caret";
    private const string CancelId = "cancel";
    private const string ClearId = "clear";
    private const string OrderId = "order";

    private static readonly MapSelectionTool[] SelectTools = [MapSelectionTool.ClickToggle, MapSelectionTool.Box, MapSelectionTool.Fence];

    [Parameter] public string MapDivId { get; set; } = "geoassets-map";

    /// <summary>The armed selection tool as its host's coordinator has it; <see cref="MapSelectionTool.None"/> in Navigate and Draw.</summary>
    [Parameter] public MapSelectionTool SelectionTool { get; set; }

    [Parameter] public int SelectionCount { get; set; }

    [Parameter] public bool SelectionBusy { get; set; }

    [Parameter] public MapSelectionNotice? SelectionNotice { get; set; }

    /// <summary>Why Draw is disabled on the active entry; <c>null</c> = Draw is allowed.</summary>
    [Parameter] public MapDrawDisabledReason? DrawDisabledReason { get; set; }

    /// <summary>Where the remembered choices are stored (<see cref="MapToolBarLogic.PreferencesKey"/>); <c>null</c> = not stored.</summary>
    [Parameter] public string? PreferencesKey { get; set; }

    /// <summary>The user asked for a selection tool; <see cref="MapSelectionTool.None"/> leaves Select.</summary>
    [Parameter] public EventCallback<MapSelectionTool> OnSelectionToolRequested { get; set; }

    /// <summary>A drawing started with the given shape; <c>null</c> = the drawing ended or was cancelled.</summary>
    [Parameter] public EventCallback<GeometryType?> OnDrawModeChanged { get; set; }

    [Parameter] public EventCallback OnClearSelection { get; set; }

    [Parameter] public EventCallback OnNoticeDismissed { get; set; }

    /// <summary>Creates a service order from the selection; the chip offers it only when the host handles it.</summary>
    [Parameter] public EventCallback OnCreateOrder { get; set; }

    [Inject] private IMapInterop MapInterop { get; set; } = null!;

    [Inject] private IAssetProvider Repository { get; set; } = null!;

    [Inject] private IPendingDrawTypeState PendingType { get; set; } = null!;

    [Inject] private IMapToolPreferenceStore PreferenceStore { get; set; } = null!;

    [Inject] private IJSRuntime JS { get; set; } = null!;

    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, ElementReference> _refs = new(StringComparer.Ordinal);

    private MapToolMode _mode = MapToolMode.Navigate;
    private MapSelectionTool _selectTool = MapSelectionTool.ClickToggle;
    private MapDrawChoice? _drawing;
    private MapToolPreferences _preferences = MapToolPreferences.Default;
    private bool _preferencesRead;
    private int _preferencesVersion;
    private string? _readKey;
    private MapSelectionTool _seenSelectionTool;
    private string? _openMenu;
    private string _search = string.Empty;
    private string _rovingId = NavigateId;
    private string? _focusPending;
    private string _announcement = string.Empty;
    private DotNetObjectReference<MapToolBar>? _selfRef;
    private bool _disposed;

    /// <summary>The active mode.</summary>
    public MapToolMode Mode => _mode;

    private bool DrawDisabled => DrawDisabledReason is not null;

    private string? DrawDisabledText => DrawDisabledReason is { } reason ? L[MapToolBarLogic.DrawDisabledKey(reason)] : null;

    private string ModeName => _mode switch
    {
        MapToolMode.Select => "select",
        MapToolMode.Draw => "draw",
        _ => "navigate"
    };

    private string MenuId(string menu) => MapDivId + "-tools-" + menu + "-menu";

    // ─── Lifecycle ────────────────────────────────────────────────────

    protected override async Task OnParametersSetAsync()
    {
        if (SelectionTool != _seenSelectionTool)
        {
            var previous = _seenSelectionTool;
            _seenSelectionTool = SelectionTool;
            if (SelectionTool != MapSelectionTool.None)
            {
                if (_mode == MapToolMode.Draw) await EndDrawingAsync();
                _mode = MapToolMode.Select;
                _selectTool = SelectionTool;
            }
            else if (previous != MapSelectionTool.None && _mode == MapToolMode.Select)
            {
                _mode = MapToolMode.Navigate;
            }
        }

        if (DrawDisabled)
        {
            if (string.Equals(_openMenu, MenuDraw, StringComparison.Ordinal)) CloseMenu();
            if (_mode == MapToolMode.Draw) await ReturnToNavigateCoreAsync();
        }

        if (!_preferencesRead || !string.Equals(_readKey, PreferencesKey, StringComparison.Ordinal))
        {
            _preferencesRead = true;
            _readKey = PreferencesKey;
            await ReadPreferencesAsync();
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender && !_disposed)
        {
            _selfRef = DotNetObjectReference.Create(this);
            try
            {
                await JS.InvokeVoidAsync("GeoAssets.mapToolShortcuts.attach", _cts.Token, _selfRef, MapDivId);
            }
            catch (JSException)
            {
            }
            catch (JSDisconnectedException)
            {
            }
            catch (OperationCanceledException) when (_disposed)
            {
            }
        }

        if (_focusPending is { } id)
        {
            _focusPending = null;
            if (_refs.TryGetValue(id, out var element))
            {
                try
                {
                    await element.FocusAsync();
                }
                catch (JSException)
                {
                }
                catch (InvalidOperationException)
                {
                }
            }
        }
    }

    // ─── Public API for the host ──────────────────────────────────────

    /// <summary>Returns to Navigate: ends a drawing (disarming the map's draw tool, the pending type and the snap scope) and
    /// leaves Select.</summary>
    public async Task ReturnToNavigateAsync()
    {
        await ReturnToNavigateCoreAsync();
        StateHasChanged();
    }

    /// <summary>A feature was drawn (its form is open): the drawing is over and the bar is back in Navigate.</summary>
    public async Task DrawingFinishedAsync()
    {
        var wasDrawing = _mode == MapToolMode.Draw || _drawing is not null;
        _drawing = null;
        PendingType.Clear();
        await MapInterop.ClearSnapTargetScopeAsync(MapDivId);
        if (_mode == MapToolMode.Draw) _mode = MapToolMode.Navigate;
        if (wasDrawing)
        {
            Announce(L["map.tools.announce.navigate"]);
            await OnDrawModeChanged.InvokeAsync(null);
        }

        StateHasChanged();
    }

    /// <summary>A shortcut pressed outside a text field (<c>GeoAssets.mapToolShortcuts</c>): <c>n</c>, <c>s</c>, <c>d</c> or
    /// <c>escape</c>, with whether a drawing or box/fence has a placed vertex.</summary>
    [JSInvokable("OnMapToolShortcutFromJs")]
    public Task OnMapToolShortcutFromJs(string key, bool gestureInProgress) => InvokeAsync(async () =>
    {
        if (_disposed) return;

        switch (key)
        {
            case not null when string.Equals(key, "n", StringComparison.OrdinalIgnoreCase):
                await ReturnToNavigateCoreAsync();
                break;
            case not null when string.Equals(key, "s", StringComparison.OrdinalIgnoreCase):
                await ArmSelectToolAsync(_mode == MapToolMode.Select ? MapToolBarLogic.CycleSelectTool(_selectTool) : _preferences.LastSelectTool);
                break;
            case not null when string.Equals(key, "d", StringComparison.OrdinalIgnoreCase):
                if (!DrawDisabled) await DrawMainAsync();
                break;
            case not null when (string.Equals(key, "escape", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(key, "esc", StringComparison.OrdinalIgnoreCase))
                               && _openMenu is not null:
                CloseMenuAndRefocus();
                break;
            case not null when string.Equals(key, "escape", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(key, "esc", StringComparison.OrdinalIgnoreCase):
                if (_mode == MapToolMode.Select && !gestureInProgress) await OnClearSelection.InvokeAsync();
                await ReturnToNavigateCoreAsync();
                break;
            default:
                return;
        }

        StateHasChanged();
    });

    // ─── Modes ────────────────────────────────────────────────────────

    private async Task ReturnToNavigateCoreAsync()
    {
        CloseMenu();
        var wasDrawing = _mode == MapToolMode.Draw || _drawing is not null;
        var wasSelecting = _mode == MapToolMode.Select || SelectionTool != MapSelectionTool.None;
        _mode = MapToolMode.Navigate;
        if (wasDrawing) await EndDrawingAsync();
        Announce(L["map.tools.announce.navigate"]);
        if (wasSelecting) await OnSelectionToolRequested.InvokeAsync(MapSelectionTool.None);
    }

    private Task NavigateClickedAsync() => ReturnToNavigateCoreAsync();

    private async Task SelectMainAsync()
    {
        if (_mode == MapToolMode.Select) return;
        await ArmSelectToolAsync(_preferences.LastSelectTool);
    }

    private async Task ArmSelectToolAsync(MapSelectionTool tool)
    {
        if (tool == MapSelectionTool.None) tool = MapSelectionTool.ClickToggle;
        CloseMenu();
        if (_mode == MapToolMode.Draw || _drawing is not null) await EndDrawingAsync();

        _mode = MapToolMode.Select;
        _selectTool = tool;
        Announce(L.GetString("map.tools.announce.select", L[ToolLabelKey(tool)]));
        if (_preferences.LastSelectTool != tool) await SavePreferencesAsync(_preferences with { LastSelectTool = tool });
        await OnSelectionToolRequested.InvokeAsync(tool);
    }

    private async Task DrawMainAsync()
    {
        if (DrawDisabled || _mode == MapToolMode.Draw) return;

        if (ResolveChoice(_preferences.LastDrawChoice) is { } choice)
            await ArmDrawAsync(choice);
        else
            OpenMenu(MenuDraw);
    }

    private async Task ArmDrawAsync(MapDrawChoice choice)
    {
        if (DrawDisabled) return;
        CloseMenu();

        var leavingSelect = _mode == MapToolMode.Select || SelectionTool != MapSelectionTool.None;
        _mode = MapToolMode.Draw;
        _drawing = choice;

        var recent = _preferences.RecentTypeIds;
        if (choice.AssetTypeId is { } typeId)
        {
            var existing = Repository.GetAssetTypes().Select(t => t.Id).ToHashSet();
            recent = MapToolBarLogic.PushRecent([.. recent.Where(existing.Contains)], typeId);
        }

        Announce(L.GetString("map.tools.announce.draw", ChoiceName(choice)));
        await SavePreferencesAsync(_preferences with { LastDrawChoice = choice, RecentTypeIds = recent });
        if (leavingSelect) await OnSelectionToolRequested.InvokeAsync(MapSelectionTool.None);

        if (choice.AssetTypeId is { } pending)
        {
            PendingType.Set(pending.ToString());
            await ApplySnapScopeAsync(choice.Geometry);
        }
        else
        {
            PendingType.Clear();
            await MapInterop.ClearSnapTargetScopeAsync(MapDivId);
        }

        await MapInterop.EnableDrawModeAsync(MapDivId, choice.Geometry);
        await OnDrawModeChanged.InvokeAsync(choice.Geometry);
    }

    private Task CancelDrawingAsync()
    {
        _rovingId = NavigateId;
        _focusPending = NavigateId;
        return ReturnToNavigateCoreAsync();
    }

    private async Task EndDrawingAsync()
    {
        _drawing = null;
        PendingType.Clear();
        await MapInterop.ClearSnapTargetScopeAsync(MapDivId);
        await MapInterop.DisableDrawModeAsync(MapDivId);
        await OnDrawModeChanged.InvokeAsync(null);
    }

    private Task ApplySnapScopeAsync(GeometryType geometry)
    {
        var scope = MapDrawTypes.ResolveSnapScope(geometry, Repository.GetAssetTypes());
        return scope is null
            ? MapInterop.ClearSnapTargetScopeAsync(MapDivId)
            : MapInterop.SetSnapTargetLayerAsync(MapDivId, scope);
    }

    /// <summary><paramref name="choice"/> as it can be drawn now: a typed choice takes its type's current shape, and is
    /// <c>null</c> when the type no longer exists or draws no fixed shape.</summary>
    private MapDrawChoice? ResolveChoice(MapDrawChoice? choice)
    {
        if (choice is null) return null;
        if (choice.AssetTypeId is not { } typeId) return MapDrawTypes.IsDrawable(choice.Geometry) ? choice : null;

        var type = Repository.GetAssetTypes().FirstOrDefault(t => t.Id == typeId);
        return type?.AllowedGeometryType is { } geometry && MapDrawTypes.IsDrawable(geometry)
            ? new MapDrawChoice(type.Id, geometry)
            : null;
    }

    private AssetType? DrawingType =>
        _drawing?.AssetTypeId is { } id ? Repository.GetAssetTypes().FirstOrDefault(t => t.Id == id) : null;

    private string ChoiceName(MapDrawChoice choice) =>
        choice.AssetTypeId is { } id && Repository.GetAssetTypes().FirstOrDefault(t => t.Id == id) is { } type
            ? type.Name
            : L[ShapeLabelKey(choice.Geometry)];

    // ─── Preferences ──────────────────────────────────────────────────

    private async Task ReadPreferencesAsync()
    {
        var key = PreferencesKey;
        var version = ++_preferencesVersion;
        var json = key is null ? null : await PreferenceStore.GetAsync(key, _cts.Token);
        if (version != _preferencesVersion || !string.Equals(key, PreferencesKey, StringComparison.Ordinal)) return;

        _preferences = MapToolPreferences.FromJson(json);
        if (_mode != MapToolMode.Select) _selectTool = _preferences.LastSelectTool;
    }

    private async Task SavePreferencesAsync(MapToolPreferences next)
    {
        _preferencesVersion++;
        _preferences = next;
        if (PreferencesKey is { } key) await PreferenceStore.SetAsync(key, next.ToJson(), _cts.Token);
    }

    // ─── Menus ────────────────────────────────────────────────────────

    private void ToggleMenu(string menu)
    {
        if (string.Equals(_openMenu, menu, StringComparison.Ordinal)) CloseMenu();
        else OpenMenu(menu);
    }

    private void OpenMenu(string menu)
    {
        if (string.Equals(menu, MenuDraw, StringComparison.Ordinal) && DrawDisabled) return;
        _openMenu = menu;
        _search = string.Empty;
        _focusPending = string.Equals(menu, MenuDraw, StringComparison.Ordinal)
            ? SearchRefId
            : MenuItemId(_mode == MapToolMode.Select ? _selectTool : _preferences.LastSelectTool);
    }

    private void CloseMenu()
    {
        _openMenu = null;
        _search = string.Empty;
    }

    private void CloseMenuAndRefocus()
    {
        var menu = _openMenu;
        CloseMenu();
        if (menu is null) return;
        _rovingId = string.Equals(menu, MenuDraw, StringComparison.Ordinal) ? DrawCaretId : SelectCaretId;
        _focusPending = _rovingId;
    }

    private bool IsMenuOpen(string menu) => string.Equals(_openMenu, menu, StringComparison.Ordinal);

    private MapDrawMenu BuildDrawMenu() =>
        MapDrawTypes.BuildMenu(Repository.GetAssetTypes(), _preferences.RecentTypeIds, _search);

    private static string MenuItemId(MapSelectionTool tool) => "menu-tool-" + ToolName(tool);

    private static string DrawItemId(string group, AssetType type) => "menu-" + group + "-" + type.Id.ToString("N");

    private static string ShapeItemId(GeometryType geometry) => "menu-untyped-" + ShapeName(geometry);

    private static string SubtoolId(MapSelectionTool tool) => "subtool-" + ToolName(tool);

    /// <summary>The Draw menu's groups of types, in display order; the types without a drawable shape are listed disabled.</summary>
    private static IEnumerable<DrawGroup> TypedGroups(MapDrawMenu menu) =>
        new DrawGroup[]
        {
            new("recent", "map.tools.draw.recent", menu.Recent, Enabled: true),
            new("points", "map.tools.draw.points", menu.Points, Enabled: true),
            new("lines", "map.tools.draw.lines", menu.Lines, Enabled: true),
            new("polygons", "map.tools.draw.polygons", menu.Polygons, Enabled: true),
            new("any", "map.tools.draw.anyGeometry", menu.AnyGeometry, Enabled: false)
        }.Where(g => g.Types.Count > 0);

    private readonly record struct DrawGroup(string Key, string LabelKey, IReadOnlyList<AssetType> Types, bool Enabled);

    /// <summary>The menu's enabled items, in order, with the label type-ahead matches.</summary>
    private IReadOnlyList<(string Id, string Label)> MenuItems()
    {
        if (IsMenuOpen(MenuSelect))
            return [.. SelectTools.Select(t => (MenuItemId(t), L[ToolLabelKey(t)]))];
        if (!IsMenuOpen(MenuDraw)) return [];

        var menu = BuildDrawMenu();
        return
        [
            .. menu.Recent.Select(t => (DrawItemId("recent", t), t.Name)),
            .. menu.Points.Select(t => (DrawItemId("points", t), t.Name)),
            .. menu.Lines.Select(t => (DrawItemId("lines", t), t.Name)),
            .. menu.Polygons.Select(t => (DrawItemId("polygons", t), t.Name)),
            .. menu.WithoutType.Select(g => (ShapeItemId(g), L[ShapeLabelKey(g)]))
        ];
    }

    private void OnMenuItemKeyDown(KeyboardEventArgs e, string id)
    {
        var items = MenuItems();
        var index = items.ToList().FindIndex(i => string.Equals(i.Id, id, StringComparison.Ordinal));
        switch (e.Key)
        {
            case "ArrowDown":
                FocusMenuItem(items, index + 1);
                break;
            case "ArrowUp":
                if (index <= 0 && IsMenuOpen(MenuDraw)) _focusPending = SearchRefId;
                else FocusMenuItem(items, index - 1);
                break;
            case "Home":
                FocusMenuItem(items, 0);
                break;
            case "End":
                FocusMenuItem(items, items.Count - 1);
                break;
            case "Escape":
                CloseMenuAndRefocus();
                break;
            case "Tab":
                CloseMenu();
                break;
            default:
                TypeAhead(items, index, e.Key);
                break;
        }
    }

    private async Task OnSearchKeyDownAsync(KeyboardEventArgs e)
    {
        switch (e.Key)
        {
            case "ArrowDown":
                FocusMenuItem(MenuItems(), 0);
                break;
            case "Escape":
                CloseMenuAndRefocus();
                break;
            case "Tab":
                CloseMenu();
                break;
            case "Enter":
                await ArmFirstMatchAsync();
                break;
        }
    }

    /// <summary>Enter in the Draw menu's search arms its first enabled item.</summary>
    private async Task ArmFirstMatchAsync()
    {
        var menu = BuildDrawMenu();
        var first = menu.Recent.Concat(menu.Points).Concat(menu.Lines).Concat(menu.Polygons).FirstOrDefault();
        if (first?.AllowedGeometryType is { } geometry)
            await ArmDrawAsync(new MapDrawChoice(first.Id, geometry));
        else if (menu.WithoutType.Count > 0)
            await ArmDrawAsync(new MapDrawChoice(null, menu.WithoutType[0]));
    }

    private void FocusMenuItem(IReadOnlyList<(string Id, string Label)> items, int index)
    {
        if (items.Count == 0) return;
        _focusPending = items[((index % items.Count) + items.Count) % items.Count].Id;
    }

    private void TypeAhead(IReadOnlyList<(string Id, string Label)> items, int index, string key)
    {
        if (key.Length != 1 || char.IsWhiteSpace(key[0]) || items.Count == 0) return;

        for (var step = 1; step <= items.Count; step++)
        {
            var candidate = items[(Math.Max(index, -1) + step) % items.Count];
            if (candidate.Label.StartsWith(key, StringComparison.CurrentCultureIgnoreCase))
            {
                _focusPending = candidate.Id;
                return;
            }
        }
    }

    // ─── Toolbar keyboard (WAI-ARIA toolbar: one tab stop, roving focus) ─────

    /// <summary>The bar's focusable controls, in order: the segments, the context strip, the chip.</summary>
    private List<string> ToolbarItems()
    {
        var items = new List<string> { NavigateId, SelectId, SelectCaretId };
        if (!DrawDisabled) items.AddRange([DrawId, DrawCaretId]);
        if (_mode == MapToolMode.Select) items.AddRange(SelectTools.Select(SubtoolId));
        if (_mode == MapToolMode.Draw && _drawing is not null) items.Add(CancelId);
        if (ShowChip)
        {
            if (SelectionCount > 0) items.Add(ClearId);
            if (OnCreateOrder.HasDelegate && MapToolBarLogic.CanCreateOrder(SelectionCount, SelectionBusy)) items.Add(OrderId);
        }

        return items;
    }

    private string CurrentRovingId
    {
        get
        {
            var items = ToolbarItems();
            return items.Contains(_rovingId, StringComparer.Ordinal) ? _rovingId : items[0];
        }
    }

    private string TabIndexOf(string id) => string.Equals(CurrentRovingId, id, StringComparison.Ordinal) ? "0" : "-1";

    private void OnToolbarFocus(string id) => _rovingId = id;

    private void OnToolbarKeyDown(KeyboardEventArgs e, string id)
    {
        var items = ToolbarItems();
        var index = items.IndexOf(id);
        if (index < 0) return;

        switch (e.Key)
        {
            case "ArrowDown" when e.AltKey || id is SelectCaretId or DrawCaretId:
                if (MenuOf(id) is { } menu) OpenMenu(menu);
                return;
            case "ArrowRight":
                MoveRoving(items, index + 1);
                break;
            case "ArrowLeft":
                MoveRoving(items, index - 1);
                break;
            case "Home":
                MoveRoving(items, 0);
                break;
            case "End":
                MoveRoving(items, items.Count - 1);
                break;
        }
    }

    private static string? MenuOf(string id) => id switch
    {
        SelectId or SelectCaretId => MenuSelect,
        DrawId or DrawCaretId => MenuDraw,
        _ => null
    };

    private void MoveRoving(List<string> items, int index)
    {
        _rovingId = items[((index % items.Count) + items.Count) % items.Count];
        _focusPending = _rovingId;
    }

    // ─── Chip and notice ─────────────────────────────────────────────

    private bool ShowChip => SelectionCount > 0 || SelectionBusy;

    private Task ClearSelectionAsync() => OnClearSelection.InvokeAsync();

    private Task CreateOrderAsync() => OnCreateOrder.InvokeAsync();

    private Task DismissNoticeAsync() => OnNoticeDismissed.InvokeAsync();

    // ─── Labels ──────────────────────────────────────────────────────

    private void Announce(string text) => _announcement = text;

    private string Shortcut(string labelKey, string key) => L.GetString("map.tools.shortcut", L[labelKey], key);

    private string SegmentTitle(string labelKey, string key, string? disabledReason = null) =>
        disabledReason ?? Shortcut(labelKey, key);

    private static string ToolName(MapSelectionTool tool) => tool switch
    {
        MapSelectionTool.Box => "box",
        MapSelectionTool.Fence => "fence",
        _ => "click"
    };

    private static string ToolLabelKey(MapSelectionTool tool) => "map.select." + ToolName(tool);

    private static string ToolTitleKey(MapSelectionTool tool) => ToolLabelKey(tool) + ".title";

    private static string ToolGlyph(MapSelectionTool tool) => tool switch
    {
        MapSelectionTool.Box => "▭",
        MapSelectionTool.Fence => "⬠",
        _ => "👆"
    };

    private static string ShapeName(GeometryType geometry) => geometry switch
    {
        GeometryType.LineString => "line",
        GeometryType.Polygon => "polygon",
        _ => "point"
    };

    private static string ShapeLabelKey(GeometryType geometry) => "map.draw." + ShapeName(geometry);

    private static string HintKey(GeometryType geometry) => "map.tools.draw.hint." + ShapeName(geometry);

    private static string ShapeGlyph(GeometryType? geometry) => geometry switch
    {
        GeometryType.Point => "📍",
        GeometryType.LineString => "〰️",
        GeometryType.Polygon => "⬡",
        _ => "✳️"
    };

    private LayerLegendSwatch SwatchOf(AssetType type) => LayerLegendSwatches.ForAssetType(type, Repository.GetLayers());

    // ─── Disposal ────────────────────────────────────────────────────

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        Dispose();

        try
        {
            await JS.InvokeVoidAsync("GeoAssets.mapToolShortcuts.detach", MapDivId);
        }
        catch (JSException)
        {
        }
        catch (JSDisconnectedException)
        {
        }
        catch (InvalidOperationException)
        {
        }

        await _cts.CancelAsync();
        _cts.Dispose();
        _selfRef?.Dispose();
    }
}
