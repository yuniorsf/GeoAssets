using SQLite;

namespace GeoAssets.MAUI.Services.Offline;

/// <summary>XD01-651: one queued field-work action (<see cref="SqliteLocalFieldWorkActionQueue"/>).</summary>
[Table("local_field_work_actions")]
internal sealed class LocalFieldWorkActionRow
{
    [PrimaryKey]
    public string Id { get; set; } = string.Empty;

    [Indexed]
    public long SequenceNumber { get; set; }

    [Indexed]
    public string ServiceOrderId { get; set; } = string.Empty;

    public string FromStatus { get; set; } = string.Empty;
    public string ToStatus { get; set; } = string.Empty;
    public string AttributesJson { get; set; } = "{}";
    public double? DeviceLongitude { get; set; }
    public double? DeviceLatitude { get; set; }
    public DateTime RecordedAtUtc { get; set; }
    public int AttemptCount { get; set; }
    public string? LastError { get; set; }

    [Indexed]
    public bool Applied { get; set; }
}
