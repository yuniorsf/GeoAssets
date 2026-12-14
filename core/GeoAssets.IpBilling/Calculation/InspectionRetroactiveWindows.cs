using System.Globalization;
using GeoAssets.IpBilling.Levantamento;

namespace GeoAssets.IpBilling.Calculation;

/// <summary>
/// Derives a Fiscalização/Ofício posting's <see cref="InspectionRetroactiveWindow"/> as
/// <see cref="InspectionLedgerPoster"/> documents it: anchored at the first day of the competência
/// of the Município's most recent validated Levantamento strictly before the order's competência,
/// ending at the first day of the order's competência (XD01-301; shared with the recalculation of
/// XD01-320).
/// </summary>
public static class InspectionRetroactiveWindows
{
    /// <summary>The window for <paramref name="competencia"/> as the validated Levantamentos stand now.</summary>
    public static async Task<InspectionRetroactiveWindow> ResolveAsync(
        ILevantamentoRepository levantamentoRepository,
        Guid municipioId,
        string competencia,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(levantamentoRepository);

        var competenciaStart = ParseCompetenciaStart(competencia);
        var baseline = await levantamentoRepository
            .GetMostRecentValidatedAsync(municipioId, competencia, ct).ConfigureAwait(false);
        DateOnly? anchor = baseline is null ? null : ParseCompetenciaStart(baseline.Competencia);
        var days = InspectionKwhConverter.RetroactiveDays(anchor, competenciaStart);

        return new InspectionRetroactiveWindow(days, anchor is null ? null : baseline!.Competencia);
    }

    /// <summary>The first day of a "yyyy-MM" competência.</summary>
    /// <exception cref="ArgumentException"><paramref name="competencia"/> is not "yyyy-MM".</exception>
    public static DateOnly ParseCompetenciaStart(string competencia) =>
        DateOnly.TryParseExact(
            $"{competencia}-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
            ? start
            : throw new ArgumentException($"'{competencia}' is not a valid 'yyyy-MM' competência.", nameof(competencia));
}
