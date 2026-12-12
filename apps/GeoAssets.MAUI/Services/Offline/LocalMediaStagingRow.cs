using SQLite;

namespace GeoAssets.MAUI.Services.Offline;

[Table("local_media_staging")]
internal sealed class LocalMediaStagingRow
{
    [PrimaryKey]
    public string Id { get; set; } = string.Empty;

    public string ServiceOrderId { get; set; } = string.Empty;
    public string LocalFilePath { get; set; } = string.Empty;
    public DateTime CapturedAtUtc { get; set; }
    public int UploadAttemptCount { get; set; }
    public bool Uploaded { get; set; }

    // XD01-652: the field-work photo's gating stage and BoQ item, and its last failed upload.
    public string? Stage { get; set; }
    public string? ItemCode { get; set; }
    public string? LastError { get; set; }
    public bool Refused { get; set; }

    // XD01-653: a FTTH drop-install evidence photo's slot.
    public string? Slot { get; set; }
}
