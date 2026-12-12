using GeoAssets.Shared.Services.FieldWork;

namespace GeoAssets.Shared.Tests.Services.Offline;

/// <summary>
/// XD01-652: the photo routes as the device sees them. Uploads are recorded (and logged to <see cref="Log"/>, shared with
/// other fakes to check ordering); <see cref="Answer"/> decides the outcome (default: stored with a new RowVersion);
/// <see cref="Keys"/> holds the evidence keys the server hands out; a <see cref="Failure"/> is thrown as a network error.
/// </summary>
internal sealed class ScriptedPhotoClient(List<string>? log = null) : IFieldWorkPhotoClient
{
    private byte _rowVersion = 200;

    internal sealed record Upload(string OrderId, string? Stage, string? ItemCode, byte[] Content, string? Slot = null);

    internal List<Upload> Uploads { get; } = [];

    internal List<string> Log { get; } = log ?? [];

    internal Dictionary<string, string> Keys { get; } = new(StringComparer.Ordinal);

    internal List<string> KeyRequests { get; } = [];

    internal Func<Upload, FieldWorkPhotoUploadOutcome?>? Answer { get; set; }

    public Exception? Failure { get; set; }

    public Task<FieldWorkPhotoUploadOutcome> UploadAsync(
        string serviceOrderId, FieldWorkPhotoTarget target, byte[] content, CancellationToken ct = default)
    {
        if (Failure is not null) throw Failure;

        var upload = new Upload(serviceOrderId, target.Stage, target.ItemCode, content, target.Slot);
        Uploads.Add(upload);
        Log.Add($"photo {serviceOrderId} {target.Stage ?? target.Slot}");
        return Task.FromResult(Answer?.Invoke(upload) ?? FieldWorkPhotoUploadOutcome.Stored([++_rowVersion], duplicate: false));
    }

    public Task<string?> GetEvidenceKeyAsync(string serviceOrderId, CancellationToken ct = default)
    {
        if (Failure is not null) throw Failure;

        KeyRequests.Add(serviceOrderId);
        return Task.FromResult(Keys.GetValueOrDefault(serviceOrderId));
    }
}
