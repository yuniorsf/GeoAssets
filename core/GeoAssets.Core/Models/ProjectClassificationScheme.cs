namespace GeoAssets.Core.Models;

/// <summary>
/// A persisted thematic classification (Project schema v2, XD01-501) of one asset type's features by one attribute,
/// for the asset type as served by <see cref="TenantDomain"/>. Its <see cref="Classes"/> are static — computed by the
/// server's classification endpoint (XD01-502) and saved with the Project.
/// </summary>
public sealed class ProjectClassificationScheme
{
    /// <summary>The distributor silo the asset type belongs to (a host name such as <c>coelba.local</c>, matched
    /// ignoring case); <c>null</c> = the shared kernel's.</summary>
    public string? TenantDomain { get; set; }

    /// <summary>The classified <see cref="AssetType.Id"/>.</summary>
    public Guid AssetTypeId { get; set; }

    /// <summary>The feature attribute classified.</summary>
    public string FieldName { get; set; } = string.Empty;

    /// <summary>How the values are split into <see cref="Classes"/>.</summary>
    public ProjectClassificationMethod Method { get; set; }

    /// <summary>The color palette the class colors were drawn from (an id known to the style UI).</summary>
    public string PaletteId { get; set; } = string.Empty;

    /// <summary>Smallest symbol size in pixels for graduated symbols; <c>null</c> = sizes not graduated.</summary>
    public double? MinSize { get; set; }

    /// <summary>Largest symbol size in pixels for graduated symbols; <c>null</c> = sizes not graduated.</summary>
    public double? MaxSize { get; set; }

    /// <summary>The classes, in legend order. Never <c>null</c> (a JSON <c>null</c> reads as empty).</summary>
    public List<ProjectClassificationClass> Classes { get; init => field = value ?? []; } = [];
}
