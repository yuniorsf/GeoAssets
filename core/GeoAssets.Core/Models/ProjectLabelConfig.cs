namespace GeoAssets.Core.Models;

/// <summary>
/// Label settings (Project schema v2, XD01-501) for one asset type's features, for the asset type as served by
/// <see cref="TenantDomain"/> — drawn by MapLibre's symbol layers (XD01-505).
/// </summary>
public sealed class ProjectLabelConfig
{
    /// <summary>The distributor silo the asset type belongs to (a host name such as <c>coelba.local</c>, matched
    /// ignoring case); <c>null</c> = the shared kernel's.</summary>
    public string? TenantDomain { get; set; }

    /// <summary>The labelled <see cref="AssetType.Id"/>.</summary>
    public Guid AssetTypeId { get; set; }

    /// <summary>Whether the labels are drawn.</summary>
    public bool Enabled { get; set; }

    /// <summary>The feature attribute whose value is the label text.</summary>
    public string TextField { get; set; } = string.Empty;

    /// <summary>Font size in pixels.</summary>
    public double FontSize { get; set; } = 12;

    /// <summary>Text color (CSS color).</summary>
    public string TextColor { get; set; } = "#000000";

    /// <summary>Halo color (CSS color).</summary>
    public string HaloColor { get; set; } = "#ffffff";

    /// <summary>Halo width in pixels; 0 = no halo.</summary>
    public double HaloWidth { get; set; } = 1;

    /// <summary>Horizontal text offset in pixels (positive = right).</summary>
    public double OffsetX { get; set; }

    /// <summary>Vertical text offset in pixels (positive = down).</summary>
    public double OffsetY { get; set; }

    /// <summary>Fixed text rotation in degrees, clockwise; <see cref="RotationField"/> wins when both are set.</summary>
    public double? RotationAngle { get; set; }

    /// <summary>Feature attribute holding each label's rotation in degrees (data-driven rotation).</summary>
    public string? RotationField { get; set; }

    /// <summary>Lowest zoom the labels are drawn at, in the app's (Leaflet) zoom scale like
    /// <see cref="AssetType.MinZoom"/>; <c>null</c> = every zoom.</summary>
    public int? MinZoom { get; set; }
}
