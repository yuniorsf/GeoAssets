namespace GeoAssets.Shared.Services.Offline;

/// <summary>
/// A locally-captured evidence photo staged on-device, awaiting upload once connectivity
/// resumes (XD01-243). Owned separately from <see cref="LocalOutboxEntry"/> since media bytes
/// are large and shouldn't round-trip through the same small JSON-mutation queue — the hardware
/// capture pipeline (XD01-244) and photo-gating engine (XD01-246) are the actual producers/
/// consumers of this store; this ticket only provisions it.
///
/// XD01-652: a field-work photo also carries its gating <see cref="Stage"/> (<c>Before</c>/<c>During</c>/<c>After</c>) and
/// BoQ <see cref="ItemCode"/>, which the upload sends; a failed upload its <see cref="LastError"/>, and one the server
/// refused (too large, badly signed, ...) <see cref="Refused"/> — it stays on the device and is not sent again.
/// XD01-653: a FTTH drop-install evidence photo names its <see cref="Slot"/> instead of a stage and item.
/// </summary>
public sealed record LocalMediaStagingEntry(
    Guid Id,
    string ServiceOrderId,
    string LocalFilePath,
    DateTime CapturedAtUtc,
    int UploadAttemptCount,
    bool Uploaded,
    string? Stage = null,
    string? ItemCode = null,
    string? LastError = null,
    bool Refused = false,
    string? Slot = null);
