using GeoAssets.IpBilling.FaturamentoLedger;

namespace GeoAssets.IpBilling.UI.Components;

/// <summary>
/// Pure view-model logic for summarizing a <see cref="FaturamentoBatchResult"/> (recarga/batch
/// load, XD01-189) into a human-readable outcome, extracted out of
/// <see cref="FaturamentoRecargaDialog"/> so it's directly unit-testable without a bUnit-style
/// component-rendering convention (this repo has none yet — same fallback pattern
/// <c>OficioDetail.IsLineSwapped</c> used in XD01-187).
/// </summary>
public static class FaturamentoBatchResultFormatter
{
    /// <summary>What a skip whose município is not resolved is called when the caller gives no localized text.</summary>
    public const string DefaultUnknownMunicipio = "Unknown municipality";

    /// <summary>
    /// The outcome text. A skipped line names its município (XD01-686) — the skip's <c>MunicipioName</c> (with
    /// <c>/UF</c> when known), else <paramref name="municipioLabel"/>'s label for its id, else
    /// <paramref name="unknownMunicipio"/> — and never shows the município's id.
    /// </summary>
    public static string Summarize(
        FaturamentoBatchResult result,
        Func<Guid, string?>? municipioLabel = null,
        string? unknownMunicipio = null)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.Skipped.Count == 0)
        {
            return result.Applied.Count == 1
                ? "1 row applied."
                : $"{result.Applied.Count} rows applied.";
        }

        var skipReasons = string.Join(
            "; ",
            result.Skipped.Select(s => $"{MunicipioText(s, municipioLabel, unknownMunicipio)} {s.Competencia}: {IpBillingErrorText.Sanitize(s.Reason)}"));
        return result.Applied.Count == 0
            ? $"No rows applied. Skipped: {skipReasons}"
            : $"{result.Applied.Count} row(s) applied. Skipped: {skipReasons}";
    }

    /// <summary>How <paramref name="skip"/>'s município is named: its name (<c>/UF</c>), the resolver's label, else the unknown text.</summary>
    public static string MunicipioText(
        FaturamentoBatchSkip skip,
        Func<Guid, string?>? municipioLabel = null,
        string? unknownMunicipio = null)
    {
        ArgumentNullException.ThrowIfNull(skip);

        if (IsName(skip.MunicipioName))
        {
            return string.IsNullOrWhiteSpace(skip.MunicipioUf)
                ? skip.MunicipioName!.Trim()
                : $"{skip.MunicipioName!.Trim()}/{skip.MunicipioUf.Trim()}";
        }

        var label = municipioLabel?.Invoke(skip.MunicipioId);
        if (IsName(label))
            return label!.Trim();

        return string.IsNullOrWhiteSpace(unknownMunicipio) ? DefaultUnknownMunicipio : unknownMunicipio;
    }

    private static bool IsName(string? text) => !string.IsNullOrWhiteSpace(text) && !Guid.TryParse(text, out _);
}
