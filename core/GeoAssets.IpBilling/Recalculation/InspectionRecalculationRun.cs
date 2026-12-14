namespace GeoAssets.IpBilling.Recalculation;

/// <summary>An applied recalculation run (XD01-320): one correction row per item, all with <see cref="RunId"/>.</summary>
public sealed record InspectionRecalculationRun(
    Guid RunId,
    Guid DistribuidoraId,
    DateTimeOffset AppliedAt,
    IReadOnlyList<InspectionRecalculationItem> Items);
