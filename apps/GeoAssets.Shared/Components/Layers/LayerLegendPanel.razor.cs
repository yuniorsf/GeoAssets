using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Navigation;
using GeoAssets.Shared.Services.LayerLegend;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace GeoAssets.Shared.Components.Layers;

/// <summary>
/// The interactive layer legend (XD01-504): every provider-pool entry as a source (shared kernel, each silo, WMS/WFS, others)
/// → its asset types → their rules and classification classes, with visibility and selectability toggles, live swatches,
/// drag-and-drop (and Alt+↑/↓) draw order and rule priority, and a ⋯ menu per row. Every change is an immutable update of the
/// current <see cref="ProjectLayerScope"/> (<see cref="LayerScopeEdits"/>) applied through <see cref="LayerScopeWorkspace"/> —
/// the open Project's (dirty → Save/autosave), else an ephemeral scope. Style editing and classification are the host's:
/// <see cref="OnConfigureStyle"/> and <see cref="OnClassify"/> (XD01-506's style drawer).
/// </summary>
public partial class LayerLegendPanel
{
    [Inject] private IProviderPool Pool { get; set; } = null!;
    [Inject] private IProjectSessionService Session { get; set; } = null!;
    [Inject] private LayerScopeWorkspace Workspace { get; set; } = null!;
    [Inject] private SidebarPanelState PanelState { get; set; } = null!;

    /// <summary>"Configure style…" (or a swatch click) on an asset type, rule or class row.</summary>
    [Parameter] public EventCallback<LayerLegendItemKey> OnConfigureStyle { get; set; }

    /// <summary>"Classify by attribute…" on an asset type row; the menu item is disabled without a handler.</summary>
    [Parameter] public EventCallback<LayerLegendItemKey> OnClassify { get; set; }

    private const string ProjectsPanelId = "projects";

    private IReadOnlyList<LayerLegendSourceNode> _sources = [];
    private readonly HashSet<Guid> _collapsedSources = [];
    private readonly HashSet<string> _expandedTypes = new(StringComparer.Ordinal);
    private string? _menuKey;
    private string? _dragGroup;
    private Guid? _dragId;
    private Guid? _dropTargetId;
    private string _announcement = string.Empty;

    protected override void OnInitialized()
    {
        Pool.Changed += OnExternalChange;
        Session.CurrentChanged += OnExternalChange;
        Session.DirtyChanged += OnExternalChange;
        Session.LayerScopeChanged += OnExternalChange;
        Session.Saved += OnSaved;
        Workspace.EphemeralChanged += OnExternalChange;
        Rebuild();
    }

    private void Rebuild() =>
        _sources = LayerLegendTreeBuilder.Build(LayerLegendSources.FromPool(Pool.All), Workspace.Current);

    private void OnExternalChange(object? sender, EventArgs e) => _ = InvokeAsync(() =>
    {
        Rebuild();
        StateHasChanged();
    });

    private void OnSaved(object? sender, Project project) => OnExternalChange(sender, EventArgs.Empty);

    private void Apply(Func<ProjectLayerScope?, ProjectLayerScope> edit)
    {
        Workspace.Apply(edit(Workspace.Current));
        Rebuild();
    }

    // --- Keys and labels ---

    private static string TypeKey(LayerLegendSourceNode source, LayerLegendAssetTypeNode type) =>
        $"{source.EntryId:N}:{type.AssetTypeId:N}";

    private static string RuleKey(LayerLegendSourceNode source, LayerLegendRuleNode rule) =>
        $"{source.EntryId:N}:{rule.AssetTypeId:N}:{rule.RuleId:N}";

    private static string ClassKey(LayerLegendSourceNode source, LayerLegendClassNode cls) =>
        $"{source.EntryId:N}:{cls.AssetTypeId:N}:c{cls.Index}";

    private string SourceLabel(LayerLegendSourceNode source) => source.Kind switch
    {
        LayerLegendSourceKind.Kernel => L["map.legend.kernel"],
        LayerLegendSourceKind.Silo => source.TenantDomain ?? source.Name,
        _ => source.Name,
    };

    private string? SourceKindLabel(LayerLegendSourceNode source) => source.Kind switch
    {
        LayerLegendSourceKind.Silo => L["map.legend.kind.silo"],
        LayerLegendSourceKind.Wms => L["map.legend.kind.wms"],
        LayerLegendSourceKind.Wfs => L["map.legend.kind.wfs"],
        _ => null,
    };

    private string RuleLabel(LayerLegendRuleNode rule) =>
        string.IsNullOrEmpty(rule.LayerName) ? L["map.legend.noLayerName"] : rule.LayerName;

    private string RuleConditions(LayerLegendRuleNode rule) =>
        string.IsNullOrEmpty(rule.ConditionSummary) ? L["map.legend.ruleAll"] : rule.ConditionSummary;

    // --- Expansion and menus ---

    private bool IsSourceExpanded(LayerLegendSourceNode source) => !_collapsedSources.Contains(source.EntryId);

    private void ToggleSource(LayerLegendSourceNode source)
    {
        if (!_collapsedSources.Remove(source.EntryId)) _collapsedSources.Add(source.EntryId);
    }

    private bool IsTypeExpanded(string key) => _expandedTypes.Contains(key);

    private void ToggleType(string key)
    {
        if (!_expandedTypes.Remove(key)) _expandedTypes.Add(key);
    }

    private bool IsMenuOpen(string key) => string.Equals(_menuKey, key, StringComparison.Ordinal);

    private void ToggleMenu(string key) => _menuKey = IsMenuOpen(key) ? null : key;

    private void CloseMenu() => _menuKey = null;

    private void OnMenuKeyDown(KeyboardEventArgs e)
    {
        if (string.Equals(e.Key, "Escape", StringComparison.Ordinal)) CloseMenu();
    }

    // --- Toggles ---

    // A tenant's source stands for every pool entry of that tenant (XD01-506): they are switched together.
    private void SetSourceEnabled(LayerLegendSourceNode source, bool enabled)
    {
        foreach (var entryId in source.EntryIds)
        {
            if (enabled) Pool.Enable(entryId);
            else Pool.Disable(entryId);
        }

        Rebuild();
    }

    private void SetTypeVisible(LayerLegendAssetTypeNode type, bool visible) =>
        Apply(s => LayerScopeEdits.SetAssetTypeVisible(s, type.TenantDomain, type.AssetTypeId, visible));

    private void ToggleTypeSelectable(LayerLegendAssetTypeNode type) =>
        Apply(s => LayerScopeEdits.SetAssetTypeSelectable(s, type.TenantDomain, type.AssetTypeId, !type.Selectable));

    private void SetRuleVisible(LayerLegendRuleNode rule, bool visible) =>
        Apply(s => LayerScopeEdits.SetRuleVisible(s, rule.TenantDomain, rule.AssetTypeId, rule.RuleId, visible));

    private void ToggleRuleSelectable(LayerLegendRuleNode rule) =>
        Apply(s => LayerScopeEdits.SetRuleSelectable(s, rule.TenantDomain, rule.AssetTypeId, rule.RuleId, !rule.Selectable));

    private void SetClassVisible(LayerLegendClassNode cls, bool visible) =>
        Apply(s => LayerScopeEdits.SetClassVisible(s, cls.TenantDomain, cls.AssetTypeId, cls.Index, visible));

    private void ToggleClassSelectable(LayerLegendClassNode cls) =>
        Apply(s => LayerScopeEdits.SetClassSelectable(s, cls.TenantDomain, cls.AssetTypeId, cls.Index, !cls.Selectable));

    private static bool Checked(ChangeEventArgs e) => e.Value is bool b ? b : bool.TryParse(e.Value?.ToString(), out var parsed) && parsed;

    // --- Menu actions ---

    private Task ConfigureStyle(LayerLegendItemKey key)
    {
        CloseMenu();
        return OnConfigureStyle.InvokeAsync(key);
    }

    private Task Classify(LayerLegendItemKey key)
    {
        CloseMenu();
        return OnClassify.InvokeAsync(key);
    }

    private bool IsSolo(LayerLegendAssetTypeNode type) =>
        LayerScopeEdits.IsSolo(_sources, type.TenantDomain, type.AssetTypeId);

    private void Solo(LayerLegendAssetTypeNode type)
    {
        CloseMenu();
        Apply(s => LayerScopeEdits.Solo(s, _sources, type.TenantDomain, type.AssetTypeId));
    }

    private void ResetType(LayerLegendAssetTypeNode type)
    {
        CloseMenu();
        Apply(s => LayerScopeEdits.ResetAssetType(s, type.TenantDomain, type.AssetTypeId));
    }

    private void ResetRule(LayerLegendRuleNode rule)
    {
        CloseMenu();
        Apply(s => LayerScopeEdits.ResetRule(s, rule.TenantDomain, rule.AssetTypeId, rule.RuleId));
    }

    private void ResetClass(LayerLegendClassNode cls)
    {
        CloseMenu();
        Apply(s => LayerScopeEdits.ResetClass(s, cls.TenantDomain, cls.AssetTypeId, cls.Index));
    }

    private void ResetToBase()
    {
        Workspace.ResetToBase();
        Rebuild();
    }

    private void OpenProjects() => PanelState.Open(ProjectsPanelId);

    // --- Reordering: drag and drop, Alt+↑/↓, menu ---

    private void MoveType(LayerLegendSourceNode source, LayerLegendAssetTypeNode type, int targetIndex)
    {
        CloseMenu();
        Apply(s => LayerScopeEdits.MoveAssetType(s, source, type.AssetTypeId, targetIndex));
        Announce(type.AssetType.Name, source.AssetTypes.Count, FindIndex(_sources, source.EntryId, type.AssetTypeId));
    }

    private void MoveRule(LayerLegendSourceNode source, LayerLegendAssetTypeNode type, LayerLegendRuleNode rule, int targetIndex)
    {
        CloseMenu();
        Apply(s => LayerScopeEdits.MoveRule(s, type, rule.RuleId, targetIndex));
        var moved = _sources.FirstOrDefault(x => x.EntryId == source.EntryId)?.AssetTypes
            .FirstOrDefault(t => t.AssetTypeId == type.AssetTypeId)?.Rules.ToList().FindIndex(r => r.RuleId == rule.RuleId) ?? -1;
        Announce(RuleLabel(rule), type.Rules.Count, moved);
    }

    private static int FindIndex(IReadOnlyList<LayerLegendSourceNode> sources, Guid entryId, Guid assetTypeId) =>
        sources.FirstOrDefault(x => x.EntryId == entryId)?.AssetTypes.ToList().FindIndex(t => t.AssetTypeId == assetTypeId) ?? -1;

    private void Announce(string name, int count, int index) =>
        _announcement = index < 0 ? string.Empty : L.GetString("map.legend.moved", name, index + 1, count);

    private void OnTypeHandleKeyDown(KeyboardEventArgs e, LayerLegendSourceNode source, LayerLegendAssetTypeNode type, int index)
    {
        if (KeyboardStep(e) is { } step) MoveType(source, type, index + step);
    }

    private void OnRuleHandleKeyDown(
        KeyboardEventArgs e, LayerLegendSourceNode source, LayerLegendAssetTypeNode type, LayerLegendRuleNode rule, int index)
    {
        if (KeyboardStep(e) is { } step) MoveRule(source, type, rule, index + step);
    }

    private static int? KeyboardStep(KeyboardEventArgs e) => e switch
    {
        { AltKey: true, Key: "ArrowUp" } => -1,
        { AltKey: true, Key: "ArrowDown" } => 1,
        _ => null,
    };

    private void OnDragStart(string group, Guid id)
    {
        _dragGroup = group;
        _dragId = id;
        _dropTargetId = null;
    }

    private void OnDragEnter(string group, Guid id)
    {
        if (string.Equals(_dragGroup, group, StringComparison.Ordinal)) _dropTargetId = id;
    }

    private void OnDragEnd()
    {
        _dragGroup = null;
        _dragId = null;
        _dropTargetId = null;
    }

    private void OnTypeDrop(LayerLegendSourceNode source, int targetIndex)
    {
        var dragged = _dragId;
        var sameGroup = string.Equals(_dragGroup, SourceGroup(source), StringComparison.Ordinal);
        OnDragEnd();
        if (!sameGroup || source.AssetTypes.FirstOrDefault(t => t.AssetTypeId == dragged) is not { } type) return;
        MoveType(source, type, targetIndex);
    }

    private void OnRuleDrop(LayerLegendSourceNode source, LayerLegendAssetTypeNode type, int targetIndex)
    {
        var dragged = _dragId;
        var sameGroup = string.Equals(_dragGroup, RuleGroup(source, type), StringComparison.Ordinal);
        OnDragEnd();
        if (!sameGroup || type.Rules.FirstOrDefault(r => r.RuleId == dragged) is not { } rule) return;
        MoveRule(source, type, rule, targetIndex);
    }

    private static string SourceGroup(LayerLegendSourceNode source) => $"s:{source.EntryId:N}";

    private static string RuleGroup(LayerLegendSourceNode source, LayerLegendAssetTypeNode type) => $"r:{TypeKey(source, type)}";

    /// <summary>The drop indicator's class for the row of <paramref name="id"/> at <paramref name="index"/> of its group.</summary>
    private string DropClass(string group, Guid id, int index, IEnumerable<Guid> order)
    {
        if (_dropTargetId != id || _dragId is not { } dragged || dragged == id
            || !string.Equals(_dragGroup, group, StringComparison.Ordinal))
        {
            return string.Empty;
        }

        var from = order.ToList().IndexOf(dragged);
        return from < index ? "legend-drop-after" : "legend-drop-before";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Pool.Changed -= OnExternalChange;
            Session.CurrentChanged -= OnExternalChange;
            Session.DirtyChanged -= OnExternalChange;
            Session.LayerScopeChanged -= OnExternalChange;
            Session.Saved -= OnSaved;
            Workspace.EphemeralChanged -= OnExternalChange;
        }

        base.Dispose(disposing);
    }
}
