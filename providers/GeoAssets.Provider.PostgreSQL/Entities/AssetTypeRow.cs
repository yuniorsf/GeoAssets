using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;

namespace GeoAssets.Provider.PostgreSQL.Entities;

/// <summary>EF Core entity that maps to the <c>asset_type</c> table.</summary>
public sealed class AssetTypeRow
{
    public Guid   Id        { get; set; } = Guid.NewGuid();
    public string Name      { get; set; } = string.Empty;
    public string Color     { get; set; } = "#3388ff";
    public string IconUrl   { get; set; } = string.Empty;
    public MarkerShape? MarkerShape { get; set; }
    public bool? IconTint { get; set; }
    public bool   IsBuiltIn { get; set; }
    public bool   IsProtected { get; set; }
    public GeometryType? AllowedGeometryType { get; set; }
    public Guid?  DefaultLayerId { get; set; }
    public string? AttributesSchemaJson { get; set; }
    public int?   MinZoom { get; set; }
    public int?   MaxZoom { get; set; }
    public List<string> Roles { get; init; } = [];
    public Guid   OrganizationId { get; set; } = Guid.Empty;

    // ── Navigation ──────────────────────────────────────────────────────────────
    public LayerRow? DefaultLayer { get; set; }
}
