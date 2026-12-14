using GeoAssets.Core.Models;
using GeoAssets.IpBilling.Calculation;
using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GeoAssets.IpBilling.Persistence;

/// <summary>
/// EF Core <see cref="IInspectionRecalculationStore"/> and <see cref="IInspectionPostingWindowWriter"/>
/// (XD01-320), on the request's <see cref="IpBillingDbContext"/> — the same unit of work as
/// <see cref="EFFaturamentoRepository"/>.
/// </summary>
public sealed class EFInspectionRecalculationStore(IpBillingDbContext db)
    : IInspectionRecalculationStore, IInspectionPostingWindowWriter
{
    private const string NpgsqlProvider = "Npgsql.EntityFrameworkCore.PostgreSQL";

    public async Task<IReadOnlyList<Municipio>> GetMunicipiosAsync(Guid distribuidoraId, CancellationToken ct = default)
    {
        var records = await db.Municipios
            .AsNoTracking()
            .Where(m => m.DistribuidoraId == distribuidoraId)
            .OrderBy(m => m.Name)
            .ThenBy(m => m.Id)
            .ToListAsync(ct).ConfigureAwait(false);

        return records.Select(IpBillingMapper.ToDomain).ToList();
    }

    public async Task<IReadOnlyList<FaturamentoPosting>> GetPostingsAsync(
        IReadOnlyCollection<Guid> municipioIds, int limit, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(municipioIds);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        var ids = municipioIds.ToList();
        var records = await db.FaturamentoPostings
            .AsNoTracking()
            .Where(p => ids.Contains(p.MunicipioId))
            .OrderBy(p => p.Id)
            .Take(limit)
            .ToListAsync(ct).ConfigureAwait(false);

        // Ordered by time in memory: SQLite cannot ORDER BY a DateTimeOffset.
        return records.OrderBy(p => p.PostedAt).ThenBy(p => p.Id).Select(IpBillingMapper.ToDomain).ToList();
    }

    public Task<T> ExecuteLockedAsync<T>(
        Guid distribuidoraId, Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);

        var strategy = db.Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(
            (distribuidoraId, work),
            async (_, state, token) =>
            {
                var transaction = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    try
                    {
                        await LockDistribuidoraAsync(state.distribuidoraId, token).ConfigureAwait(false);
                        var result = await state.work(token).ConfigureAwait(false);
                        await db.SaveChangesAsync(token).ConfigureAwait(false);
                        await transaction.CommitAsync(token).ConfigureAwait(false);
                        return result;
                    }
                    catch
                    {
                        db.ChangeTracker.Clear();
                        throw;
                    }
                }
            },
            verifySucceeded: null,
            ct);
    }

    public async Task StageCorrectionAsync(FaturamentoPostingCorrection correction, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(correction);

        var posting = await db.FaturamentoPostings
            .FirstOrDefaultAsync(p => p.Id == correction.PostingId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Faturamento posting '{correction.PostingId}' not found.");

        posting.IsProvisional = false;
        posting.RetroactiveDays = correction.NewRetroactiveDays;
        posting.RetroactiveAnchorCompetencia = correction.NewAnchorCompetencia;

        if (correction.Outcome == InspectionRecalculationOutcome.Applied)
        {
            var ledger = await db.Faturamentos
                .FirstOrDefaultAsync(f => f.MunicipioId == posting.MunicipioId && f.Competencia == posting.Competencia, ct)
                .ConfigureAwait(false)
                ?? throw new InvalidOperationException(
                    $"No Faturamento ledger entry for município '{posting.MunicipioId}', competência '{posting.Competencia}'.");

            posting.DeltaOrBaselineKwh = correction.NewKwh;
            ledger.KwhFaturado = IpEnergyMath.Round(ledger.KwhFaturado + correction.DifferenceKwh);
        }

        await db.FaturamentoPostingCorrections.AddAsync(IpBillingMapper.ToRecord(correction), ct).ConfigureAwait(false);
    }

    public async Task<PagedResult<FaturamentoPostingCorrection>> GetCorrectionsPageAsync(
        Guid distribuidoraId, int page, int pageSize, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);

        var query = db.FaturamentoPostingCorrections.AsNoTracking().Where(c => c.DistribuidoraId == distribuidoraId);
        var totalCount = await query.CountAsync(ct).ConfigureAwait(false);
        var records = await query
            .OrderByDescending(c => c.AppliedAt)
            .ThenBy(c => c.Competencia)
            .ThenBy(c => c.ServiceOrderId)
            .ThenBy(c => c.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct).ConfigureAwait(false);

        return new PagedResult<FaturamentoPostingCorrection>
        {
            Items      = records.Select(IpBillingMapper.ToDomain).ToList(),
            TotalCount = totalCount,
        };
    }

    public async Task RecordRetroactiveWindowAsync(
        string serviceOrderId, string competencia, InspectionRetroactiveWindow window, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceOrderId);
        ArgumentException.ThrowIfNullOrWhiteSpace(competencia);
        ArgumentNullException.ThrowIfNull(window);

        var posting = db.FaturamentoPostings.Local.FirstOrDefault(p =>
                string.Equals(p.ServiceOrderId, serviceOrderId, StringComparison.Ordinal) &&
                string.Equals(p.Competencia, competencia, StringComparison.Ordinal))
            ?? await db.FaturamentoPostings
                .FirstOrDefaultAsync(p => p.ServiceOrderId == serviceOrderId && p.Competencia == competencia, ct)
                .ConfigureAwait(false);
        if (posting is null)
        {
            return;
        }

        posting.RetroactiveDays = window.Days;
        posting.RetroactiveAnchorCompetencia = window.AnchorCompetencia;
    }

    /// <summary>
    /// Holds the Distribuidora's row until the transaction ends, so two applies for one
    /// Distribuidora run one after the other. PostgreSQL only: other providers (the tests' SQLite)
    /// rely on the transaction alone.
    /// </summary>
    private Task LockDistribuidoraAsync(Guid distribuidoraId, CancellationToken ct) =>
        string.Equals(db.Database.ProviderName, NpgsqlProvider, StringComparison.Ordinal)
            ? db.Database.ExecuteSqlInterpolatedAsync(
                $"""SELECT 1 FROM "Distribuidoras" WHERE "Id" = {distribuidoraId} FOR UPDATE""", ct)
            : Task.CompletedTask;
}
