using FluentAssertions;
using GeoAssets.Shared.Services.LayerLegend;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerLegend;

/// <summary>XD01-504 — <see cref="LayerLegendTenant"/>: blank names the shared kernel, a silo matches ignoring case.</summary>
public sealed class LayerLegendTenantTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("coelba.local", "coelba.local")]
    [InlineData("  coelba.local ", "coelba.local")]
    [InlineData("COELBA.local", "COELBA.local")]
    public void Normalize_BlankIsTheKernel_OtherwiseTrimmed(string? input, string? expected) =>
        LayerLegendTenant.Normalize(input).Should().Be(expected);

    [Theory]
    [InlineData(null, null, true)]
    [InlineData(null, "", true)]
    [InlineData(" ", null, true)]
    [InlineData("coelba.local", "COELBA.LOCAL", true)]
    [InlineData("coelba.local", " coelba.local ", true)]
    [InlineData("coelba.local", null, false)]
    [InlineData(null, "coelba.local", false)]
    [InlineData("coelba.local", "cemig.local", false)]
    public void Same_MatchesNormalizedIgnoringCase(string? a, string? b, bool expected) =>
        LayerLegendTenant.Same(a, b).Should().Be(expected);
}
