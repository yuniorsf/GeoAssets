using SQLite;

namespace GeoAssets.MAUI.Services.Offline;

/// <summary>XD01-674: a field-work order's US catalog item codes (JSON), in the encrypted offline database.</summary>
[Table("local_field_work_item_codes")]
internal sealed class LocalFieldWorkItemCodeRow
{
    [PrimaryKey]
    public string ServiceOrderId { get; set; } = string.Empty;

    public string CodesJson { get; set; } = "[]";

    public DateTime FetchedAtUtc { get; set; }
}
