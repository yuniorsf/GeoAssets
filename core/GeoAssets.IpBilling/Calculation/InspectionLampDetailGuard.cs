using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.Repositories;

namespace GeoAssets.IpBilling.Calculation;

/// <summary>
/// Refuses a Fiscalização/Ofício upload or validation whose lines lack lamp detail where
/// <see cref="LampDetailRequirement"/> requires it (XD01-320).
/// </summary>
public static class InspectionLampDetailGuard
{
    /// <summary>The spreadsheet row of the first data row: row 1 is the header.</summary>
    public const int FirstDataRowNumber = 2;

    /// <exception cref="InspectionLampDetailRequiredException">Lamp detail is required for
    /// <paramref name="competencia"/> and <paramref name="findMissing"/> names any line.</exception>
    public static async Task EnsureAsync(
        IDistribuidoraReader distribuidoras,
        Municipio municipio,
        string competencia,
        Func<IReadOnlyList<InspectionLampDetailMissing>> findMissing,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(distribuidoras);
        ArgumentNullException.ThrowIfNull(municipio);
        ArgumentNullException.ThrowIfNull(findMissing);

        if (municipio.DistribuidoraId is not { } distribuidoraId)
        {
            return;
        }

        var distribuidora = await distribuidoras.GetByIdAsync(distribuidoraId, ct).ConfigureAwait(false);
        if (LampDetailRequirement.RequiredFrom(distribuidora, competencia) is not { } requiredFrom)
        {
            return;
        }

        var missing = findMissing();
        if (missing.Count > 0)
        {
            throw new InspectionLampDetailRequiredException(competencia, requiredFrom, missing);
        }
    }

    /// <summary>
    /// The uploaded rows without lamp detail. Row numbers count from
    /// <see cref="FirstDataRowNumber"/> in upload order — the parser's own numbering, since an
    /// upload only reaches the service when the parser rejected no row.
    /// </summary>
    public static IReadOnlyList<InspectionLampDetailMissing> MissingRows<TRow>(
        IReadOnlyList<TRow> rows,
        Func<TRow, bool> hasLampDetail,
        Func<TRow, string> codigoInstalacao,
        Func<TRow, string> operationGroup)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(hasLampDetail);
        ArgumentNullException.ThrowIfNull(codigoInstalacao);
        ArgumentNullException.ThrowIfNull(operationGroup);

        return rows
            .Select((row, index) => (Row: row, Index: index))
            .Where(r => !hasLampDetail(r.Row))
            .Select(r => new InspectionLampDetailMissing(
                FirstDataRowNumber + r.Index, codigoInstalacao(r.Row), operationGroup(r.Row)))
            .ToList();
    }
}
