namespace GeoAssets.FieldService.Contractors;

/// <summary>
/// XD01-645: what a US catalog write must hold — the stored column limits, positive factors — and how a new version joins
/// its item code's history: versions only append, the new one effective after every earlier one, and the version still in
/// effect is closed where the new one starts, so at most one version is in effect at any instant
/// (<see cref="IUsCatalogRepository.FindEffectiveAsync"/>).
/// </summary>
public static class UsCatalogRules
{
    public const int MaxItemCodeLength = 64;
    public const int MaxUnitLength = 32;
    public const int MaxDescriptionLength = 4096;

    /// <summary>Why <paramref name="request"/> can't be stored, or null.</summary>
    public static string? Refusal(UsCatalogEntryRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.ItemCode) || request.ItemCode.Trim().Length > MaxItemCodeLength)
            return $"An item code of 1 to {MaxItemCodeLength} characters is required.";
        return Refusal(new UsCatalogEntryEdit(request.Description, request.Unit, request.BaseUsFactor, request.RegionalMultiplier, request.MonetaryConversionRate));
    }

    /// <summary>Why <paramref name="edit"/> can't be stored, or null.</summary>
    public static string? Refusal(UsCatalogEntryEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        if (string.IsNullOrWhiteSpace(edit.Unit) || edit.Unit.Trim().Length > MaxUnitLength)
            return $"A unit of 1 to {MaxUnitLength} characters is required.";
        if (edit.Description is { Length: > MaxDescriptionLength })
            return $"The description is longer than {MaxDescriptionLength} characters.";
        if (edit.BaseUsFactor <= 0 || edit.RegionalMultiplier <= 0)
            return "The base US factor and the regional multiplier must be positive.";
        if (edit.MonetaryConversionRate < 0)
            return "The monetary conversion rate can't be negative.";
        return null;
    }

    /// <summary>
    /// How a version effective from <paramref name="effectiveFrom"/> joins <paramref name="versionsOfCode"/> (the item code's
    /// existing versions): <see cref="UsCatalogVersionPlan.Refused"/> when it doesn't start after every one of them, or after
    /// the last one's end; otherwise the version to close at <paramref name="effectiveFrom"/>, if one is still in effect.
    /// </summary>
    public static UsCatalogVersionPlan PlanNewVersion(IReadOnlyCollection<UsCatalogItem> versionsOfCode, DateTime effectiveFrom)
    {
        ArgumentNullException.ThrowIfNull(versionsOfCode);
        var latest = versionsOfCode.OrderBy(v => v.EffectiveFrom).LastOrDefault();
        if (latest is null)
            return new UsCatalogVersionPlan(Refused: false, ToClose: null);

        if (effectiveFrom <= latest.EffectiveFrom || (latest.EffectiveTo is { } end && effectiveFrom < end))
            return new UsCatalogVersionPlan(Refused: true, ToClose: null);

        return new UsCatalogVersionPlan(Refused: false, ToClose: latest.EffectiveTo is null ? latest : null);
    }
}
