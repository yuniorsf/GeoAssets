namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>XD01-652: the FieldService server's photo routes for a field-work order.</summary>
public interface IFieldWorkPhotoClient
{
    /// <summary>Uploads a signed photo of <paramref name="serviceOrderId"/> as evidence of <paramref name="target"/>. A network failure throws.</summary>
    Task<FieldWorkPhotoUploadOutcome> UploadAsync(
        string serviceOrderId, FieldWorkPhotoTarget target, byte[] content, CancellationToken ct = default);

    /// <summary>The order's evidence key, or null when the server has none for the caller (the order out of reach, evidence unconfigured).</summary>
    Task<string?> GetEvidenceKeyAsync(string serviceOrderId, CancellationToken ct = default);
}
