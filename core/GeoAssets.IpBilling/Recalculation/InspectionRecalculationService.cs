using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using GeoAssets.Core.Models;
using GeoAssets.IpBilling.Calculation;
using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.Repositories;

namespace GeoAssets.IpBilling.Recalculation;

/// <summary>
/// Default <see cref="IInspectionRecalculationService"/> (XD01-320).
///
/// <para><b>What a run covers.</b> Every Fiscalização/Ofício posting
/// (<see cref="FaturamentoPostingMode.Accumulate"/>) of the Municípios currently linked to the
/// Distribuidora, provisional or not. Each is recomputed from its order's stored lines with the
/// Distribuidora's chart as it stands (<see cref="InspectionLampChartResolver"/>): points with lamp
/// detail at their chart row, points without at the chart's mean watts per point — final once the
/// chart is the Distribuidora's real one.</para>
///
/// <para><b>Window.</b> A posting's stored <see cref="FaturamentoPosting.RetroactiveDays"/> is kept;
/// a posting made before XD01-320 stores none and gets the window as the validated Levantamentos
/// stand now (<see cref="InspectionRetroactiveWindows"/>), recorded as "old window unknown".</para>
///
/// <para><b>Outcome.</b> <see cref="InspectionRecalculationOutcome.Superseded"/> when a Set
/// (Levantamento) or Overwrite (manual) posting of the same Município and competência came after
/// it — the ledger figure no longer contains its delta, so nothing is posted;
/// <see cref="InspectionRecalculationOutcome.Unchanged"/> when the kWh is the same;
/// <see cref="InspectionRecalculationOutcome.Applied"/> otherwise, posting new − current kWh to the
/// posting's own competência. The difference is always taken against the posting's current kWh, so
/// runs compose and a run with nothing changed posts nothing. Every outcome clears
/// <see cref="FaturamentoPosting.IsProvisional"/> and writes a <see cref="FaturamentoPostingCorrection"/>.</para>
///
/// <para><b>Apply.</b> All or nothing: refused while any posting fails to recompute, the
/// Distribuidora's chart has no row, or the run exceeds <see cref="MaxPostingsPerRun"/>; recomputed
/// under the Distribuidora's row lock and refused when the result's token differs from the
/// previewed one.</para>
/// </summary>
public sealed class InspectionRecalculationService(
    IDistribuidoraReader distribuidoras,
    IInspectionChartSources chartSources,
    IInspectionLineSource lineSource,
    IInspectionRecalculationStore store,
    TimeProvider timeProvider) : IInspectionRecalculationService
{
    /// <summary>The most postings (of any mode) one run reads for a Distribuidora's Municípios.</summary>
    public const int MaxPostingsPerRun = 5_000;

    public const string NoChart = "no-chart";
    public const string TooManyPostings = "too-many-postings";
    public const string LampNotInChart = "lamp-not-in-chart";
    public const string StandardWattageUnavailable = "standard-wattage-unavailable";
    public const string LinesNotFound = "lines-not-found";
    public const string LinesInconsistent = "lines-inconsistent";

    public async Task<InspectionRecalculationPreview> PreviewAsync(Guid distribuidoraId, CancellationToken ct = default)
    {
        await EnsureDistribuidoraAsync(distribuidoraId, ct).ConfigureAwait(false);
        return await ComputeAsync(distribuidoraId, ct).ConfigureAwait(false);
    }

    public async Task<InspectionRecalculationRun> ApplyAsync(
        Guid distribuidoraId, string token, string requestedBy, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestedBy);

        await EnsureDistribuidoraAsync(distribuidoraId, ct).ConfigureAwait(false);

        return await store.ExecuteLockedAsync(
            distribuidoraId,
            async lockedCt =>
            {
                var current = await ComputeAsync(distribuidoraId, lockedCt).ConfigureAwait(false);
                if (current.HasErrors)
                {
                    throw new InspectionRecalculationBlockedException(current);
                }

                if (!string.Equals(current.Token, token, StringComparison.Ordinal))
                {
                    throw new InspectionRecalculationStaleException(current);
                }

                var runId = Guid.NewGuid();
                var appliedAt = timeProvider.GetUtcNow();
                foreach (var item in current.Items)
                {
                    await store.StageCorrectionAsync(ToCorrection(item, runId, distribuidoraId, requestedBy, appliedAt), lockedCt)
                        .ConfigureAwait(false);
                }

                return new InspectionRecalculationRun(runId, distribuidoraId, appliedAt, current.Items);
            },
            ct).ConfigureAwait(false);
    }

    public Task<PagedResult<FaturamentoPostingCorrection>> GetCorrectionsPageAsync(
        Guid distribuidoraId, int page, int pageSize, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        return store.GetCorrectionsPageAsync(distribuidoraId, page, pageSize, ct);
    }

    /// <summary>
    /// The token of a result: a SHA-256 over every item's posting id, current kWh, new kWh, outcome,
    /// new window and error, in posting-id order, plus the blocking error.
    /// </summary>
    public static string ComputeToken(IReadOnlyList<InspectionRecalculationItem> items, string? blockingError)
    {
        ArgumentNullException.ThrowIfNull(items);

        var text = new StringBuilder();
        text.Append(blockingError ?? "-").Append('\n');
        foreach (var item in items.OrderBy(i => i.PostingId))
        {
            text.Append(CultureInfo.InvariantCulture, $"{item.PostingId:N}|{item.OldKwh}|{item.NewKwh}|{item.Outcome}|")
                .Append(CultureInfo.InvariantCulture, $"{item.NewWindow?.Days}|{item.NewWindow?.AnchorCompetencia}|{item.ErrorCode}\n");
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private async Task EnsureDistribuidoraAsync(Guid distribuidoraId, CancellationToken ct)
    {
        if (await distribuidoras.GetByIdAsync(distribuidoraId, ct).ConfigureAwait(false) is null)
        {
            throw new KeyNotFoundException($"Distribuidora '{distribuidoraId}' not found.");
        }
    }

    private async Task<InspectionRecalculationPreview> ComputeAsync(Guid distribuidoraId, CancellationToken ct)
    {
        var hasChart = await chartSources.DistribuidoraChart
            .GetMeanTotalBilledWAsync(distribuidoraId, ct).ConfigureAwait(false) is not null;
        var blockingError = hasChart ? null : NoChart;

        var municipios = await store.GetMunicipiosAsync(distribuidoraId, ct).ConfigureAwait(false);
        var postings = municipios.Count == 0
            ? []
            : await store.GetPostingsAsync(municipios.Select(m => m.Id).ToList(), MaxPostingsPerRun + 1, ct).ConfigureAwait(false);
        if (postings.Count > MaxPostingsPerRun)
        {
            return BuildPreview(distribuidoraId, [], TooManyPostings);
        }

        var items = new List<InspectionRecalculationItem>();
        foreach (var posting in postings.Where(p => p.Mode == FaturamentoPostingMode.Accumulate))
        {
            items.Add(await RecomputeAsync(distribuidoraId, posting, postings, ct).ConfigureAwait(false));
        }

        return BuildPreview(distribuidoraId, items, blockingError);
    }

    private static InspectionRecalculationPreview BuildPreview(
        Guid distribuidoraId, IReadOnlyList<InspectionRecalculationItem> items, string? blockingError) =>
        new(distribuidoraId, ComputeToken(items, blockingError), items, blockingError);

    private async Task<InspectionRecalculationItem> RecomputeAsync(
        Guid distribuidoraId, FaturamentoPosting posting, IReadOnlyList<FaturamentoPosting> postings, CancellationToken ct)
    {
        var oldWindow = posting.RetroactiveDays is { } storedDays
            ? new InspectionRetroactiveWindow(storedDays, posting.RetroactiveAnchorCompetencia)
            : null;

        IReadOnlyList<InspectionPointEntry>? entries;
        try
        {
            entries = await lineSource.GetEntriesAsync(posting.ServiceOrderId, ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex)
        {
            return Failed(posting, oldWindow, LinesInconsistent, ex.Message);
        }

        if (entries is null)
        {
            return Failed(posting, oldWindow, LinesNotFound, $"No Fiscalização or Ofício lines are stored for order '{posting.ServiceOrderId}'.");
        }

        var newWindow = oldWindow ?? await InspectionRetroactiveWindows
            .ResolveAsync(chartSources.Levantamentos, posting.MunicipioId, posting.Competencia, ct).ConfigureAwait(false);
        var chart = await InspectionLampChartResolver
            .ResolveAsync(chartSources.DistribuidoraChart, chartSources.StandardChart, distribuidoraId, entries, ct)
            .ConfigureAwait(false);

        InspectionKwhResult conversion;
        try
        {
            var start = InspectionRetroactiveWindows.ParseCompetenciaStart(posting.Competencia);
            conversion = InspectionKwhConverter.Convert(
                entries, chart, DateTime.DaysInMonth(start.Year, start.Month), newWindow.Days);
        }
        catch (InspectionLampNotInChartException ex)
        {
            return Failed(posting, oldWindow, LampNotInChart, ex.Message);
        }
        catch (InspectionStandardWattageUnavailableException ex)
        {
            return Failed(posting, oldWindow, StandardWattageUnavailable, ex.Message);
        }

        return Decide(posting, postings, oldWindow, newWindow, conversion);
    }

    private static InspectionRecalculationItem Decide(
        FaturamentoPosting posting,
        IReadOnlyList<FaturamentoPosting> postings,
        InspectionRetroactiveWindow? oldWindow,
        InspectionRetroactiveWindow newWindow,
        InspectionKwhResult conversion)
    {
        var supersededBy = postings
            .Where(p => p.MunicipioId == posting.MunicipioId &&
                        string.Equals(p.Competencia, posting.Competencia, StringComparison.Ordinal) &&
                        p.Mode is FaturamentoPostingMode.Set or FaturamentoPostingMode.Overwrite &&
                        p.PostedAt > posting.PostedAt)
            .OrderByDescending(p => p.PostedAt)
            .FirstOrDefault();

        var newKwh = conversion.DeltaKwh;
        var outcome = supersededBy is not null
            ? InspectionRecalculationOutcome.Superseded
            : newKwh == posting.DeltaOrBaselineKwh
                ? InspectionRecalculationOutcome.Unchanged
                : InspectionRecalculationOutcome.Applied;
        var difference = outcome == InspectionRecalculationOutcome.Applied
            ? IpEnergyMath.Round(newKwh - posting.DeltaOrBaselineKwh)
            : 0m;

        return new InspectionRecalculationItem(
            posting.Id,
            posting.ServiceOrderId,
            posting.MunicipioId,
            posting.Competencia,
            posting.IsProvisional,
            posting.DeltaOrBaselineKwh,
            newKwh,
            difference,
            outcome,
            oldWindow,
            newWindow,
            conversion.StandardWattsPerPoint,
            supersededBy?.Id);
    }

    private static InspectionRecalculationItem Failed(
        FaturamentoPosting posting, InspectionRetroactiveWindow? oldWindow, string code, string message) =>
        new(
            posting.Id,
            posting.ServiceOrderId,
            posting.MunicipioId,
            posting.Competencia,
            posting.IsProvisional,
            posting.DeltaOrBaselineKwh,
            NewKwh: null,
            DifferenceKwh: 0m,
            Outcome: null,
            oldWindow,
            NewWindow: null,
            StandardWattsPerPoint: null,
            SupersededByPostingId: null,
            code,
            message);

    private static FaturamentoPostingCorrection ToCorrection(
        InspectionRecalculationItem item, Guid runId, Guid distribuidoraId, string requestedBy, DateTimeOffset appliedAt) =>
        new()
        {
            RunId = runId,
            DistribuidoraId = distribuidoraId,
            PostingId = item.PostingId,
            ServiceOrderId = item.ServiceOrderId,
            MunicipioId = item.MunicipioId,
            Competencia = item.Competencia,
            Outcome = item.Outcome!.Value,
            WasProvisional = item.WasProvisional,
            OldKwh = item.OldKwh,
            NewKwh = item.NewKwh!.Value,
            DifferenceKwh = item.DifferenceKwh,
            OldRetroactiveDays = item.OldWindow?.Days,
            OldAnchorCompetencia = item.OldWindow?.AnchorCompetencia,
            NewRetroactiveDays = item.NewWindow!.Days,
            NewAnchorCompetencia = item.NewWindow.AnchorCompetencia,
            StandardWattsPerPoint = item.StandardWattsPerPoint,
            SupersededByPostingId = item.SupersededByPostingId,
            RequestedBy = requestedBy,
            AppliedAt = appliedAt,
        };
}
