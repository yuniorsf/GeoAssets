using FluentAssertions;
using GeoAssets.Ingestion.Profiles.Bdgd;
using Xunit;

namespace GeoAssets.Ingestion.Tests.Profiles;

public sealed class BdgdDomainsTests
{
    [Theory]
    [InlineData("TTEN", "49", "13,8 kV")]
    [InlineData("TTEN", "72", "34,5 kV")]
    [InlineData("TTEN", "10", "220 V")]
    [InlineData("TTEN", "15", "380 V")]
    [InlineData("TUNI", "22", "Chave fusível")]
    [InlineData("TUNI", "32", "Religador")]
    [InlineData("TUNI", "29", "Disjuntor")]
    [InlineData("TPONNOT", "POS", "Poste")]
    [InlineData("TPONNOT", "TOR", "Torre")]
    [InlineData("TNOROPE", "A", "Aberta")]
    [InlineData("TNOROPE", "F", "Fechada")]
    [InlineData("TESTMAT", "CO", "Concreto")]
    [InlineData("TESTR", "CI", "Circular")]
    public void Label_KnownCode_ReturnsThePrintedDescription(string domain, string code, string expected)
    {
        BdgdDomains.Label(domain, code).Should().Be(expected);
    }

    [Fact]
    public void Label_UnknownDomain_IsNull()
    {
        BdgdDomains.Label("TXXXX", "49").Should().BeNull();
    }

    [Fact]
    public void Label_UnknownCode_IsNull()
    {
        BdgdDomains.Label("TTEN", "does-not-exist").Should().BeNull();
    }

    [Fact]
    public void Label_NullCode_IsNull()
    {
        BdgdDomains.Label("TTEN", null).Should().BeNull();
    }

    [Fact]
    public void Label_CodesAreCaseSensitive()
    {
        BdgdDomains.Label("TPONNOT", "pos").Should().BeNull();
    }
}
