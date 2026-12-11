namespace GeoAssets.FieldService.Server;

/// <summary>
/// XD01-652: <c>FieldService:Evidence</c> — the field-work photos' signing key and upload limit.
/// <see cref="SigningKey"/> is the one secret every order's evidence key is derived from
/// (<see cref="FieldService.FieldWork.FieldWorkEvidenceKeys"/>); unset (the default), the photo and evidence-key routes
/// answer <c>503 field-work.evidence-unconfigured</c>, and one shorter than
/// <see cref="FieldService.FieldWork.FieldWorkEvidenceKeys.MinimumSigningKeyLength"/> fails the startup.
/// </summary>
internal sealed class FieldWorkEvidenceOptions
{
    public const string SectionName = "FieldService:Evidence";

    /// <summary>The default largest photo accepted: 5 MiB.</summary>
    public const long DefaultMaxPhotoBytes = 5L * 1024 * 1024;

    public string? SigningKey { get; set; }

    public long MaxPhotoBytes { get; set; } = DefaultMaxPhotoBytes;
}
