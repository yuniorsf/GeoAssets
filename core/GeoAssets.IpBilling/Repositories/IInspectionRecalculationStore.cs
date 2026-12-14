using GeoAssets.Core.Models;
using GeoAssets.IpBilling.Models;

namespace GeoAssets.IpBilling.Repositories;

/// <summary>Persistence the Fiscalização/Ofício recalculation needs (XD01-320).</summary>
public interface IInspectionRecalculationStore
{
    /// <summary>The Municípios currently linked to the Distribuidora.</summary>
    Task<IReadOnlyList<Municipio>> GetMunicipiosAsync(Guid distribuidoraId, CancellationToken ct = default);

    /// <summary>
    /// Postings (any mode) of <paramref name="municipioIds"/>, at most <paramref name="limit"/>,
    /// ordered oldest first by <see cref="FaturamentoPosting.PostedAt"/>. Which postings are left
    /// out past the limit is unspecified: callers ask for one more than they accept and refuse a
    /// result that reaches it.
    /// </summary>
    Task<IReadOnlyList<FaturamentoPosting>> GetPostingsAsync(
        IReadOnlyCollection<Guid> municipioIds, int limit, CancellationToken ct = default);

    /// <summary>
    /// Runs <paramref name="work"/> in one transaction holding the Distribuidora's row lock, saves
    /// what it changed and commits; nothing is kept when it throws.
    /// </summary>
    Task<T> ExecuteLockedAsync<T>(
        Guid distribuidoraId, Func<CancellationToken, Task<T>> work, CancellationToken ct = default);

    /// <summary>
    /// Stages one correction: inserts its row and, by its outcome, updates the posting (clears
    /// <see cref="FaturamentoPosting.IsProvisional"/>, stores the new window and — when applied —
    /// its new kWh) and adds its difference to the competência's ledger figure.
    /// </summary>
    Task StageCorrectionAsync(FaturamentoPostingCorrection correction, CancellationToken ct = default);

    /// <summary>One page of the Distribuidora's correction rows, newest first.</summary>
    Task<PagedResult<FaturamentoPostingCorrection>> GetCorrectionsPageAsync(
        Guid distribuidoraId, int page, int pageSize, CancellationToken ct = default);
}
