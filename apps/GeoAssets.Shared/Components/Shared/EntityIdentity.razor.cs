using Microsoft.AspNetCore.Components;

namespace GeoAssets.Shared.Components.Shared;

/// <summary>
/// An entity as people know it (XD01-681): its human label first — or, when there is none, a muted fallback such as
/// <c>common.unknownUser</c> — then its identifier as a <see cref="CopyableIdBadge"/>. A label that is itself a raw
/// identifier (equal to <see cref="Id"/>, or a GUID) counts as no label, so no raw GUID reaches the visible text.
/// </summary>
public sealed partial class EntityIdentity
{
    private const string NoFallback = "—";

    /// <summary>The entity's human label (name, title, alias).</summary>
    [Parameter] public string? Label { get; set; }

    /// <summary>The muted text shown when there is no label; "—" when not set.</summary>
    [Parameter] public string? Fallback { get; set; }

    /// <summary>The entity's identifier, shown as a copyable badge.</summary>
    [Parameter] public string? Id { get; set; }

    [Parameter] public bool ShowId { get; set; } = true;

    [Parameter] public CopyableIdMode IdMode { get; set; } = CopyableIdMode.Compact;

    /// <summary>Muted text after the label (a code, a state).</summary>
    [Parameter] public string? SecondaryText { get; set; }

    private bool HasLabel =>
        !string.IsNullOrWhiteSpace(Label)
        && !string.Equals(Label.Trim(), Id?.Trim(), StringComparison.OrdinalIgnoreCase)
        && !Guid.TryParse(Label, out _);

    private string FallbackText => string.IsNullOrWhiteSpace(Fallback) ? NoFallback : Fallback;
}
