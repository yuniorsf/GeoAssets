using GeoAssets.Core.Models;
using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.Repositories;

namespace GeoAssets.IpBilling.Tests.Recalculation;

/// <summary>
/// An in-memory <see cref="IInspectionRecalculationStore"/> that stages corrections on copies and
/// keeps them only when the locked work returns, like the EF store's transaction.
/// </summary>
internal sealed class InMemoryRecalculationStore : IInspectionRecalculationStore
{
    private List<FaturamentoPostingCorrection> _staged = [];

    public List<Municipio> Municipios { get; } = [];
    public List<FaturamentoPosting> Postings { get; } = [];
    public Dictionary<(Guid MunicipioId, string Competencia), decimal> Ledger { get; } = [];
    public List<FaturamentoPostingCorrection> Corrections { get; } = [];
    public List<Guid> LockedDistribuidoras { get; } = [];
    public int? LastLimit { get; private set; }

    /// <summary>Runs before the locked work, e.g. to change data between preview and apply.</summary>
    public Action? OnLock { get; set; }

    public Task<IReadOnlyList<Municipio>> GetMunicipiosAsync(Guid distribuidoraId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Municipio>>(Municipios.Where(m => m.DistribuidoraId == distribuidoraId).ToList());

    public Task<IReadOnlyList<FaturamentoPosting>> GetPostingsAsync(
        IReadOnlyCollection<Guid> municipioIds, int limit, CancellationToken ct = default)
    {
        LastLimit = limit;
        return Task.FromResult<IReadOnlyList<FaturamentoPosting>>(Postings
            .Where(p => municipioIds.Contains(p.MunicipioId))
            .OrderBy(p => p.PostedAt)
            .Take(limit)
            .ToList());
    }

    public async Task<T> ExecuteLockedAsync<T>(
        Guid distribuidoraId, Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
    {
        LockedDistribuidoras.Add(distribuidoraId);
        OnLock?.Invoke();
        _staged = [];
        var result = await work(ct);
        foreach (var correction in _staged)
        {
            Commit(correction);
        }

        return result;
    }

    public Task StageCorrectionAsync(FaturamentoPostingCorrection correction, CancellationToken ct = default)
    {
        _staged.Add(correction);
        return Task.CompletedTask;
    }

    public Task<PagedResult<FaturamentoPostingCorrection>> GetCorrectionsPageAsync(
        Guid distribuidoraId, int page, int pageSize, CancellationToken ct = default)
    {
        var rows = Corrections.Where(c => c.DistribuidoraId == distribuidoraId).OrderByDescending(c => c.AppliedAt).ToList();
        return Task.FromResult(new PagedResult<FaturamentoPostingCorrection>
        {
            Items = rows.Skip((page - 1) * pageSize).Take(pageSize).ToList(),
            TotalCount = rows.Count,
        });
    }

    private void Commit(FaturamentoPostingCorrection correction)
    {
        var posting = Postings.Single(p => p.Id == correction.PostingId);
        posting.IsProvisional = false;
        posting.RetroactiveDays = correction.NewRetroactiveDays;
        posting.RetroactiveAnchorCompetencia = correction.NewAnchorCompetencia;
        if (correction.Outcome == InspectionRecalculationOutcome.Applied)
        {
            posting.DeltaOrBaselineKwh = correction.NewKwh;
            var key = (posting.MunicipioId, posting.Competencia);
            Ledger[key] = Ledger.GetValueOrDefault(key) + correction.DifferenceKwh;
        }

        Corrections.Add(correction);
    }
}
