using System.Globalization;

namespace GeoAssets.Domain.Electrical.Continuity;

/// <summary>
/// Computes a PRODIST-style excess-ratio compensation amount per violated indicator:
/// <c>coefficient × excessRatio × referenceValue</c>, summed across DIC/FIC/DMIC. Zero for an
/// indicator that didn't exceed its limit.
///
/// This implements the general excess-ratio <i>shape</i> PRODIST Módulo 8 compensation
/// calculations follow, not a specific, numerically-verified ANEEL formula — see
/// <see cref="CompensationCoefficients"/>'s own doc comment for why the coefficients are a
/// required caller-supplied parameter rather than a constant. <paramref name="referenceValue"/>
/// (the consumer unit's billing reference PRODIST's formula multiplies by — e.g. its average
/// monthly energy consumption value) is likewise caller-supplied, not computed here.
/// </summary>
public static class CompensationCalculator
{
    public static CompensationResult Calculate(
        ContinuityComplianceResult compliance,
        CompensationCoefficients coefficients,
        decimal referenceValue)
    {
        ArgumentNullException.ThrowIfNull(compliance);
        ArgumentNullException.ThrowIfNull(coefficients);

        return new CompensationResult(
            Dic: AmountFor(compliance.Dic, coefficients.Dic, referenceValue),
            Fic: AmountFor(compliance.Fic, coefficients.Fic, referenceValue),
            Dmic: AmountFor(compliance.Dmic, coefficients.Dmic, referenceValue));
    }

    private static decimal AmountFor(IndicatorComplianceStatus status, decimal coefficient, decimal referenceValue)
    {
        if (!status.Exceeded || double.IsPositiveInfinity(status.ExcessRatio)) return status.Exceeded ? coefficient * referenceValue : 0m;
        return coefficient * ExcessRatioToDecimal(status.ExcessRatio) * referenceValue;
    }

    /// <summary>The significant digits an excess ratio keeps before it multiplies money (XD01-595).</summary>
    public const int ExcessRatioSignificantDigits = 15;

    /// <summary>
    /// XD01-595: the excess ratio as the <see cref="decimal"/> the compensation multiplies, rounded to
    /// <see cref="ExcessRatioSignificantDigits"/> significant digits through its round-trip text (<c>"G15"</c>, which every
    /// runtime formats the same), never through a <c>(decimal)double</c> cast: .NET 10's cast rounds to 15 significant digits
    /// (<c>0.2</c>), .NET 11's keeps the binary value (<c>0.2000000000000000111022302463</c>), and a money amount must not
    /// change with the runtime. 15 digits is what .NET 10's cast gives, so no amount computed today changes. A ratio too large
    /// for a <see cref="decimal"/> throws <see cref="OverflowException"/>, as the cast did.
    /// </summary>
    public static decimal ExcessRatioToDecimal(double excessRatio)
    {
        if (!double.IsFinite(excessRatio))
            throw new ArgumentOutOfRangeException(nameof(excessRatio), excessRatio, "An excess ratio must be finite to multiply money.");

        return decimal.Parse(
            excessRatio.ToString("G" + ExcessRatioSignificantDigits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture),
            NumberStyles.Float, CultureInfo.InvariantCulture);
    }
}
