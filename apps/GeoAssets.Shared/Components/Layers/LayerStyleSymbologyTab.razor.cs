using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Services.LayerLegend;
using GeoAssets.Shared.Services.LayerStyle;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace GeoAssets.Shared.Components.Layers;

/// <summary>
/// The style drawer's Symbology tab (XD01-506): a light/dark preview card of the effective styles, the asset type's style
/// controls (<see cref="LayerStyleFields"/>) and its catalog rules as cards — evaluation order (↑/↓, Alt+↑/↓: the Project's
/// <c>PriorityOverride</c>), a style override each, their conditions read only (a Project overrides the catalog's rules, it
/// cannot add or change one).
/// </summary>
public partial class LayerStyleSymbologyTab
{
    private const int MaxPreviewRules = 6;
    private const int MaxPreviewClasses = 6;
    private static readonly string[] Themes = ["light", "dark"];

    /// <summary>The asset type edited.</summary>
    [Parameter, EditorRequired] public LayerStyleSource Source { get; set; } = null!;

    /// <summary>The working copy.</summary>
    [Parameter, EditorRequired] public LayerStyleDraft Draft { get; set; } = null!;

    /// <summary>The attribute names the pickers suggest.</summary>
    [Parameter] public IReadOnlyList<string> AttributeKeys { get; set; } = [];

    /// <summary>On a MapLibre map, whether each attribute is in the tiles (XD01-512); <c>null</c> = no marks.</summary>
    [Parameter] public LayerStyleTileAttributes? TileAttributes { get; set; }

    /// <summary>A rule to show expanded when the tab opens (the legend's rule row).</summary>
    [Parameter] public Guid? InitialRuleId { get; set; }

    /// <summary>Raised after every edit.</summary>
    [Parameter] public EventCallback OnChanged { get; set; }

    private readonly HashSet<Guid> _expanded = [];
    private Guid? _seededRuleId;
    private string _announcement = string.Empty;

    private LayerLegendSwatch TypeBase => LayerStylePreview.TypeBase(Source);

    private LayerLegendSwatch TypeSwatch => LayerStylePreview.TypeSwatch(Source, Draft);

    private IReadOnlyList<LayerLegendSwatch> ClassSwatches => LayerStylePreview.ClassSwatches(Source, Draft);

    private GeometryType? Geometry => LayerStylePreview.GeometryOf(Source);

    protected override void OnParametersSet()
    {
        if (InitialRuleId is { } ruleId && _seededRuleId != ruleId)
        {
            _seededRuleId = ruleId;
            _expanded.Add(ruleId);
        }
    }

    private string RuleName(LayerStyleRuleDraft rule) =>
        Source.Layers.FirstOrDefault(l => l.Id == rule.Rule.LayerId)?.Name is { Length: > 0 } name ? name : L["map.legend.noLayerName"];

    private string Conditions(LayerStyleRuleDraft rule) =>
        LayerLegendTreeBuilder.ConditionSummary(rule.Rule) is { Length: > 0 } summary ? summary : L["map.legend.ruleAll"];

    private void ToggleRule(LayerStyleRuleDraft rule)
    {
        if (!_expanded.Remove(rule.RuleId)) _expanded.Add(rule.RuleId);
    }

    private Task MoveRule(LayerStyleRuleDraft rule, int targetIndex)
    {
        if (!Draft.MoveRule(rule.RuleId, targetIndex)) return Task.CompletedTask;
        var position = Draft.Rules.FindIndex(r => r.RuleId == rule.RuleId);
        _announcement = L.GetString("map.legend.moved", RuleName(rule), position + 1, Draft.Rules.Count);
        return OnChanged.InvokeAsync();
    }

    private Task OnRuleKeyDown(KeyboardEventArgs e, LayerStyleRuleDraft rule, int index) => e switch
    {
        { AltKey: true, Key: "ArrowUp" } => MoveRule(rule, index - 1),
        { AltKey: true, Key: "ArrowDown" } => MoveRule(rule, index + 1),
        _ => Task.CompletedTask,
    };
}
