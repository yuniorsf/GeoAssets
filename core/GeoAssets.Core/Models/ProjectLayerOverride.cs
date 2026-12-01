namespace GeoAssets.Core.Models;

/// <summary>
/// Overrides visibility/order on an existing <see cref="Layer"/> (via its persisted row). v1 only
/// supports overriding an existing layer — no inline/ad hoc Project-local layers. Schema v2 (XD01-501)
/// scopes it to a <see cref="TenantDomain"/> and adds <see cref="Selectable"/> and a <see cref="Style"/> override.
/// </summary>
public sealed class ProjectLayerOverride
{
    /// <summary>The distributor silo the layer belongs to (a host name such as <c>coelba.local</c>, matched ignoring
    /// case); <c>null</c> = the shared kernel's (XD01-501).</summary>
    public string? TenantDomain { get; set; }

    public Guid LayerId { get; set; }
    public bool Visible { get; set; } = true;
    public int SortOrder { get; set; }

    /// <summary>Whether the layer's features can be clicked/selected. Defaults to <c>true</c> (XD01-501).</summary>
    public bool Selectable { get; set; } = true;

    /// <summary>Style laid over the layer's own; <c>null</c> keeps the layer's style (XD01-501).</summary>
    public ProjectStyleOverride? Style { get; set; }
}
