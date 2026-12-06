using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Services;

/// <summary>
/// The text the map shows over itself for a confirmed write its entry rolled back (XD01-495): a write that never reached
/// the server says so — the user's session may have ended (<see cref="FeatureWriteOutcome.NotSent"/>, XD01-586) —, a
/// refusal with a reason gives it, any other the server's refusal.
/// </summary>
public static class WriteRejectionNotice
{
    public const string NotSentKey = "map.writeRejectedNotSent";
    public const string RefusedKey = "map.writeRejected";
    public const string RefusedWithReasonKey = "map.writeRejectedReason";

    public static string TextOf(FeatureWriteResult result, IJsonStringLocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(localizer);
        if (result.Outcome == FeatureWriteOutcome.NotSent) return localizer[NotSentKey];
        return string.IsNullOrWhiteSpace(result.Reason)
            ? localizer[RefusedKey]
            : localizer.GetString(RefusedWithReasonKey, result.Reason);
    }
}
