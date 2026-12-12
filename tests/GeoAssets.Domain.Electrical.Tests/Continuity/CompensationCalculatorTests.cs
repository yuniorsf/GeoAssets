using FluentAssertions;
using GeoAssets.Domain.Electrical.Continuity;
using Xunit;

namespace GeoAssets.Domain.Electrical.Tests.Continuity;

public class CompensationCalculatorTests
{
    private static readonly CompensationCoefficients Coefficients = new(Dic: 10m, Fic: 5m, Dmic: 3m);

    [Fact]
    public void Calculate_NoIndicatorExceeded_ResultIsZero()
    {
        var compliance = new ContinuityComplianceResult(
            new IndicatorComplianceStatus(false, 0), new IndicatorComplianceStatus(false, 0), new IndicatorComplianceStatus(false, 0));

        var result = CompensationCalculator.Calculate(compliance, Coefficients, referenceValue: 100m);

        result.Total.Should().Be(0m);
    }

    [Fact]
    public void Calculate_DicExceededByHalf_AppliesCoefficientTimesRatioTimesReferenceValue()
    {
        var compliance = new ContinuityComplianceResult(
            new IndicatorComplianceStatus(true, 0.5), new IndicatorComplianceStatus(false, 0), new IndicatorComplianceStatus(false, 0));

        var result = CompensationCalculator.Calculate(compliance, Coefficients, referenceValue: 100m);

        result.Dic.Should().Be(10m * 0.5m * 100m);
        result.Fic.Should().Be(0m);
        result.Dmic.Should().Be(0m);
        result.Total.Should().Be(result.Dic);
    }

    [Fact]
    public void Calculate_MultipleIndicatorsExceeded_TotalIsTheSumOfEach()
    {
        var compliance = new ContinuityComplianceResult(
            new IndicatorComplianceStatus(true, 0.2), new IndicatorComplianceStatus(true, 1.0), new IndicatorComplianceStatus(false, 0));

        var result = CompensationCalculator.Calculate(compliance, Coefficients, referenceValue: 50m);

        var expectedDic = 10m * 0.2m * 50m;
        var expectedFic = 5m * 1.0m * 50m;
        result.Total.Should().Be(expectedDic + expectedFic);
    }

    // ── XD01-595: the ratio's decimal doesn't depend on the runtime's double-to-decimal cast ──

    [Theory]
    [InlineData(0.1, "0.1")]
    [InlineData(0.2, "0.2")]
    [InlineData(0.3, "0.3")]
    [InlineData(1.0 / 3.0, "0.333333333333333")]
    [InlineData(2.0 / 3.0, "0.666666666666667")]
    [InlineData(1e-5, "0.00001")]
    [InlineData(12.5, "12.5")]
    public void ExcessRatioToDecimal_KeepsFifteenSignificantDigits_WhatEveryRuntimeFormats(double ratio, string expected)
    {
        var converted = CompensationCalculator.ExcessRatioToDecimal(ratio);

        converted.Should().Be(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture));
        converted.ToString(System.Globalization.CultureInfo.InvariantCulture).Should().Be(expected, "no binary tail survives the conversion");
    }

    [Theory]
    [InlineData(0.1, "100")]
    [InlineData(0.2, "200")]
    [InlineData(0.3, "300")]
    [InlineData(1.0 / 3.0, "333.333333333333")]
    public void Calculate_ARatioNotExactInBinary_GivesTheExactAmount(double ratio, string expected)
    {
        var compliance = new ContinuityComplianceResult(
            new IndicatorComplianceStatus(true, ratio), new IndicatorComplianceStatus(false, 0), new IndicatorComplianceStatus(false, 0));

        var result = CompensationCalculator.Calculate(compliance, Coefficients, referenceValue: 100m);

        result.Dic.Should().Be(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Calculate_TheMultipleIndicatorsCase_IsExactlyThreeHundredAndFifty()
    {
        var compliance = new ContinuityComplianceResult(
            new IndicatorComplianceStatus(true, 0.2), new IndicatorComplianceStatus(true, 1.0), new IndicatorComplianceStatus(false, 0));

        CompensationCalculator.Calculate(compliance, Coefficients, referenceValue: 50m).Total.Should().Be(350m);
    }

    [Fact]
    public void Calculate_AnInfiniteExcess_StillPaysCoefficientTimesReference()
    {
        var compliance = new ContinuityComplianceResult(
            new IndicatorComplianceStatus(true, double.PositiveInfinity), new IndicatorComplianceStatus(false, 0), new IndicatorComplianceStatus(false, 0));

        CompensationCalculator.Calculate(compliance, Coefficients, referenceValue: 100m).Dic.Should().Be(1000m);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.NegativeInfinity)]
    public void ExcessRatioToDecimal_ANonFiniteRatio_IsRefused(double ratio)
    {
        var convert = () => CompensationCalculator.ExcessRatioToDecimal(ratio);

        convert.Should().Throw<ArgumentOutOfRangeException>();
    }
}
