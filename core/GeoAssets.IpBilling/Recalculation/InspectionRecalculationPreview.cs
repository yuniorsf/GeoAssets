namespace GeoAssets.IpBilling.Recalculation;

/// <summary>
/// What applying a Distribuidora's recalculation would do now (XD01-320). Nothing was changed.
/// <see cref="Token"/> identifies exactly these results: apply recomputes and refuses when its
/// own token differs (<see cref="InspectionRecalculationStaleException"/>). Apply is refused while
/// <see cref="HasErrors"/>.
/// </summary>
/// <param name="BlockingError">A reason the whole run cannot be applied: <c>no-chart</c> (the
/// Distribuidora's lamp chart has no row) or <c>too-many-postings</c> (more than
/// <see cref="InspectionRecalculationService.MaxPostingsPerRun"/>); <c>null</c> otherwise.</param>
public sealed record InspectionRecalculationPreview(
    Guid DistribuidoraId,
    string Token,
    IReadOnlyList<InspectionRecalculationItem> Items,
    string? BlockingError = null)
{
    public bool HasErrors => BlockingError is not null || Items.Any(i => i.ErrorCode is not null);
}
