using GeoAssets.Core.Models;
using GeoAssets.IpBilling.Models;

namespace GeoAssets.IpBilling.Recalculation;

/// <summary>
/// Client of <c>GeoAssets.IpBilling.Server</c>'s Distribuidora recalculation and lamp-detail
/// requirement routes (XD01-320), for the Distribuidoras admin page.
/// </summary>
public interface IInspectionRecalculationRestClient
{
    Task<InspectionRecalculationPreview> PreviewAsync(Guid distribuidoraId, CancellationToken ct = default);

    /// <exception cref="InspectionRecalculationStaleException">409: changed since the preview.</exception>
    /// <exception cref="InspectionRecalculationBlockedException">422: the recalculation has errors.</exception>
    Task<InspectionRecalculationRun> ApplyAsync(Guid distribuidoraId, string token, CancellationToken ct = default);

    Task<PagedResult<FaturamentoPostingCorrection>> GetCorrectionsPageAsync(
        Guid distribuidoraId, int page, int pageSize, CancellationToken ct = default);

    /// <summary>Sets (a "yyyy-MM") or clears (<c>null</c>) the Distribuidora's lamp-detail-required-from competência.</summary>
    Task SetLampDetailRequiredFromAsync(Guid distribuidoraId, string? competencia, CancellationToken ct = default);
}
