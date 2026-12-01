using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Services.LayerStyle;

/// <summary>
/// The style drawer's working copy of one catalog <see cref="LayerRule"/>'s Project override (XD01-506): its evaluation
/// priority and its style. Its visibility and selectability are the legend's, never the drawer's.
/// </summary>
public sealed class LayerStyleRuleDraft
{
    /// <summary>Creates the draft of <paramref name="rule"/>.</summary>
    public LayerStyleRuleDraft(LayerRule rule, int? priorityOverride, ProjectStyleOverride style)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(style);
        Rule = rule;
        PriorityOverride = priorityOverride;
        Style = style;
    }

    /// <summary>The catalog rule (read only: a Project overrides rules, it never adds or changes one).</summary>
    public LayerRule Rule { get; }

    /// <summary>The rule's id.</summary>
    public Guid RuleId => Rule.Id;

    /// <summary>The Project's priority of the rule (lower = evaluated first); <c>null</c> keeps the rule's own.</summary>
    public int? PriorityOverride { get; set; }

    /// <summary>The priority the rule is evaluated with.</summary>
    public int EffectivePriority => PriorityOverride ?? Rule.Priority;

    /// <summary>The rule's style override, edited in place; every member <c>null</c> = the rule's layer's style.</summary>
    public ProjectStyleOverride Style { get; }
}
