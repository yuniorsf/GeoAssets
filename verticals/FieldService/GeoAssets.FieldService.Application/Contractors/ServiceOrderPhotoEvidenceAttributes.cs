using System.Text.Json;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Workflow.Orders;

namespace GeoAssets.FieldService.Contractors;

/// <summary>
/// Reads which (BoQ item, <see cref="PhotoGatingStage"/>) pairs an order already has captured
/// photo evidence for (XD01-246), from <see cref="IServiceOrder.Attributes"/> — same
/// attribute-bag convention <see cref="ServiceOrderBoqAttributes"/> already documents for
/// <c>boqLines</c>, no dedicated column:
/// <code>
///   Attributes["photoEvidenceStages"] = "[{\"itemCode\":\"US-EL-014\",\"stage\":\"Before\",\"evidenceHash\":\"&lt;base64 HMAC signature&gt;\"}]"
/// </code>
/// The evidence hash itself is whatever <c>EvidenceCaptureResult.Signature</c>
/// (<c>GeoAssets.Shared</c>, XD01-244) produced at capture time — this type only reads the bag,
/// it does not capture or validate a signature itself (that already happened at capture time;
/// re-verification, if ever needed, is <c>EvidenceCaptureService.Verify</c>'s job against the
/// actual photo bytes, not this attribute record).
/// </summary>
public static class ServiceOrderPhotoEvidenceAttributes
{
    public const string EvidenceStagesKey = "photoEvidenceStages";

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly JsonSerializerOptions WriteOptions = new(JsonSerializerDefaults.Web);

    public static IReadOnlyList<(string ItemCode, PhotoGatingStage Stage, string EvidenceHash)> ReadEvidenceStages(
        IReadOnlyDictionary<string, string> attributes)
    {
        ArgumentNullException.ThrowIfNull(attributes);

        if (!attributes.TryGetValue(EvidenceStagesKey, out var raw) || string.IsNullOrWhiteSpace(raw))
            return [];

        var parsed = JsonSerializer.Deserialize<List<PhotoEvidenceStageDto>>(raw, JsonOptions)
            ?? throw new InvalidOperationException($"ServiceOrder.Attributes['{EvidenceStagesKey}'] could not be parsed as a photo-evidence-stage array.");

        return parsed.ConvertAll(e => (e.ItemCode, Enum.Parse<PhotoGatingStage>(e.Stage, ignoreCase: true), e.EvidenceHash));
    }

    /// <summary>
    /// XD01-652: the attribute's value with (<paramref name="itemCode"/>, <paramref name="stage"/>,
    /// <paramref name="evidenceHash"/>) added — the entries already there kept in their order, an identical entry not
    /// added twice. Written by the photo upload route on the server and by the device when it stages a photo.
    /// </summary>
    public static string WithEvidence(
        IReadOnlyDictionary<string, string> attributes, string itemCode, PhotoGatingStage stage, string evidenceHash)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        ArgumentException.ThrowIfNullOrEmpty(itemCode);
        ArgumentException.ThrowIfNullOrEmpty(evidenceHash);

        var entries = ReadEvidenceStages(attributes)
            .Select(e => new PhotoEvidenceStageDto(e.ItemCode, e.Stage.ToString(), e.EvidenceHash))
            .ToList();
        var added = new PhotoEvidenceStageDto(itemCode, stage.ToString(), evidenceHash);
        if (!entries.Contains(added))
            entries.Add(added);

        return JsonSerializer.Serialize(entries, WriteOptions);
    }

    private sealed record PhotoEvidenceStageDto(string ItemCode, string Stage, string EvidenceHash);
}
