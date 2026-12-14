using GeoAssets.IpBilling.Models;

namespace GeoAssets.IpBilling.Calculation;

/// <summary>
/// Whether a Fiscalização/Ofício order must carry lamp type and wattage on every line (XD01-320):
/// yes when its Município's <see cref="Distribuidora"/> has a
/// <see cref="Distribuidora.LampDetailRequiredFrom"/> and the order's competência is at or after
/// it. A Município without a Distribuidora is never required.
/// </summary>
public static class LampDetailRequirement
{
    /// <summary>The Distribuidora's required-from competência when it applies to
    /// <paramref name="competencia"/>, else <c>null</c>.</summary>
    public static string? RequiredFrom(Distribuidora? distribuidora, string competencia)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(competencia);

        var requiredFrom = distribuidora?.LampDetailRequiredFrom;
        if (string.IsNullOrWhiteSpace(requiredFrom))
        {
            return null;
        }

        // "yyyy-MM" sorts chronologically under ordinal comparison.
        return string.CompareOrdinal(competencia, requiredFrom) >= 0 ? requiredFrom : null;
    }

    /// <summary>Whether <paramref name="value"/> is a valid "yyyy-MM" competência.</summary>
    public static bool IsValidCompetencia(string? value) =>
        value is { Length: 7 } &&
        DateOnly.TryParseExact(
            $"{value}-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out _);
}
