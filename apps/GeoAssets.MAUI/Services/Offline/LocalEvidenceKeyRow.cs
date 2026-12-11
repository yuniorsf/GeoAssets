using SQLite;

namespace GeoAssets.MAUI.Services.Offline;

/// <summary>XD01-652: a field-work order's evidence key, in the encrypted offline database.</summary>
[Table("local_evidence_keys")]
internal sealed class LocalEvidenceKeyRow
{
    [PrimaryKey]
    public string ServiceOrderId { get; set; } = string.Empty;

    public string Key { get; set; } = string.Empty;
}
