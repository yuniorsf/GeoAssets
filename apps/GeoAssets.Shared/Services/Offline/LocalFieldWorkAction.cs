namespace GeoAssets.Shared.Services.Offline;

/// <summary>
/// XD01-651: a field-work transition the technician made on the device, queued until sync replays it through the
/// guarded transition route. <paramref name="Id"/> is its idempotency key on the server; <paramref name="FromStatus"/> →
/// <paramref name="ToStatus"/> may be the same status (a measurement or answers recorded without moving the order);
/// <paramref name="DeviceLongitude"/>/<paramref name="DeviceLatitude"/> are where it was made (the arrival's geofence).
/// </summary>
public sealed record LocalFieldWorkAction(
    Guid Id,
    long SequenceNumber,
    string ServiceOrderId,
    string FromStatus,
    string ToStatus,
    IReadOnlyDictionary<string, string> Attributes,
    double? DeviceLongitude,
    double? DeviceLatitude,
    DateTime RecordedAtUtc,
    int AttemptCount = 0,
    string? LastError = null);
