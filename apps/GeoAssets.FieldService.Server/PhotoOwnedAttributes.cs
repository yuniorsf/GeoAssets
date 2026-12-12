using GeoAssets.FieldService.Contractors;
using GeoAssets.FieldService.FieldWork;

namespace GeoAssets.FieldService.Server;

/// <summary>
/// XD01-653: the order attributes only the photo route writes — <c>photoEvidenceStages</c> (XD01-652) and
/// <c>ftthEvidenceSlots</c> — as it stores each photo. A transition request naming one has it dropped, so photo gating can
/// only be satisfied by photos the server actually holds.
/// </summary>
internal static class PhotoOwnedAttributes
{
    public static bool Contains(string key) =>
        string.Equals(key, ServiceOrderPhotoEvidenceAttributes.EvidenceStagesKey, StringComparison.Ordinal)
        || string.Equals(key, ServiceOrderFtthEvidenceAttributes.CapturedSlotsKey, StringComparison.Ordinal);
}
