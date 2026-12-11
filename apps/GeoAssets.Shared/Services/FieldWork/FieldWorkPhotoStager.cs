using GeoAssets.FieldService.Contractors;
using GeoAssets.Shared.Services.Evidence;
using GeoAssets.Shared.Services.Offline;

namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>
/// XD01-652: keeps a captured field-work photo on the device until sync uploads it — its signed bytes written through
/// <see cref="IFieldWorkPhotoFiles"/>, an entry staged in <see cref="ILocalMediaStagingStore"/> with its stage and BoQ item,
/// and the device's copy of the order naming it in <c>photoEvidenceStages</c> (as the server will once it has the photo).
/// Works offline: nothing here reaches the network.
/// </summary>
public sealed class FieldWorkPhotoStager(
    ILocalServiceOrderStore orders,
    ILocalMediaStagingStore staging,
    IFieldWorkPhotoFiles files,
    TimeProvider timeProvider)
{
    public async Task<LocalMediaStagingEntry> StageAsync(
        string serviceOrderId, EvidenceCaptureResult capture, PhotoGatingStage stage, string itemCode, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(serviceOrderId);
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentException.ThrowIfNullOrWhiteSpace(itemCode);

        var order = await orders.GetAsync(serviceOrderId, ct).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Service order '{serviceOrderId}' is not on this device.");

        var id = Guid.NewGuid();
        var path = await files.SaveAsync(id, capture.SignedJpegBytes, ct).ConfigureAwait(false);
        var entry = new LocalMediaStagingEntry(
            id, serviceOrderId, path, timeProvider.GetUtcNow().UtcDateTime, UploadAttemptCount: 0, Uploaded: false,
            Stage: stage.ToString(), ItemCode: itemCode);
        await staging.StageAsync(entry, ct).ConfigureAwait(false);

        order.Attributes[ServiceOrderPhotoEvidenceAttributes.EvidenceStagesKey] =
            ServiceOrderPhotoEvidenceAttributes.WithEvidence(order.Attributes, itemCode, stage, capture.Signature);
        await orders.UpsertAsync(order, ct).ConfigureAwait(false);

        return entry;
    }
}
