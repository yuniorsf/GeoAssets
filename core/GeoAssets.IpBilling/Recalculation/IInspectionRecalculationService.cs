using GeoAssets.Core.Models;
using GeoAssets.IpBilling.Models;

namespace GeoAssets.IpBilling.Recalculation;

/// <summary>
/// Recalculates a Distribuidora's Fiscalização/Ofício ledger postings with its lamp chart as it
/// stands (XD01-320) — see <see cref="InspectionRecalculationService"/> for the rules.
/// </summary>
public interface IInspectionRecalculationService
{
    /// <summary>What applying would do now. Changes nothing.</summary>
    /// <exception cref="KeyNotFoundException">No such Distribuidora.</exception>
    Task<InspectionRecalculationPreview> PreviewAsync(Guid distribuidoraId, CancellationToken ct = default);

    /// <summary>
    /// Recomputes under the Distribuidora's lock and, when the result is still the one
    /// <paramref name="token"/> names, applies it in one transaction.
    /// </summary>
    /// <exception cref="KeyNotFoundException">No such Distribuidora.</exception>
    /// <exception cref="InspectionRecalculationBlockedException">The recalculation has errors.</exception>
    /// <exception cref="InspectionRecalculationStaleException">The result differs from <paramref name="token"/>'s.</exception>
    Task<InspectionRecalculationRun> ApplyAsync(
        Guid distribuidoraId, string token, string requestedBy, CancellationToken ct = default);

    /// <summary>One page of the Distribuidora's correction rows, newest first.</summary>
    Task<PagedResult<FaturamentoPostingCorrection>> GetCorrectionsPageAsync(
        Guid distribuidoraId, int page, int pageSize, CancellationToken ct = default);
}
