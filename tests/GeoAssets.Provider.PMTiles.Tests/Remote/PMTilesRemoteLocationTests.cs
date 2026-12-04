using FluentAssertions;
using GeoAssets.Provider.PMTiles.Remote;
using Xunit;

namespace GeoAssets.Provider.PMTiles.Tests.Remote;

/// <summary>XD01-549 — which URLs a remote archive is read from: https, http on loopback only, no credentials.</summary>
public sealed class PMTilesRemoteLocationTests
{
    [Theory]
    [InlineData("https://tiles.example/poles.pmtiles", true)]
    [InlineData("HTTPS://tiles.example/poles.pmtiles", true)]
    [InlineData("http://tiles.example/poles.pmtiles", true)]
    [InlineData("/data/offline-packs/poles.pmtiles", false)]
    [InlineData("C:\\packs\\poles.pmtiles", false)]
    [InlineData("file:///data/poles.pmtiles", false)]
    [InlineData("ftp://tiles.example/poles.pmtiles", false)]
    [InlineData("poles.pmtiles", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsRemote_OnlyForAnAbsoluteHttpUrl(string? value, bool remote)
    {
        PMTilesRemoteLocation.IsRemote(value).Should().Be(remote);
    }

    [Theory]
    [InlineData("https://tiles.example/poles.pmtiles")]
    [InlineData("https://tiles.example:8443/a/poles.pmtiles?X-Amz-Signature=abc")]
    [InlineData("http://localhost:5000/poles.pmtiles")]
    [InlineData("http://127.0.0.1:5000/poles.pmtiles")]
    [InlineData("http://[::1]:5000/poles.pmtiles")]
    public void AnHttpsUrl_OrHttpOnLoopback_IsAccepted(string value)
    {
        PMTilesRemoteLocation.TryGet(value, out var url, out var problem).Should().BeTrue(problem);
        url!.OriginalString.Should().Be(value);
    }

    [Theory]
    [InlineData("http://tiles.example/poles.pmtiles", "*https://*")]
    [InlineData("http://10.0.0.5/poles.pmtiles", "*https://*")]
    [InlineData("https://user:secret@tiles.example/poles.pmtiles", "*credentials*")]
    [InlineData("/data/poles.pmtiles", "*absolute https:// URL*")]
    public void AnythingElse_IsRefused(string value, string message)
    {
        PMTilesRemoteLocation.TryGet(value, out _, out var problem).Should().BeFalse();
        problem.Should().Match(message);
    }

    [Fact]
    public void ARedactedUrl_KeepsNoQuery()
    {
        PMTilesRemoteLocation.Redact(new Uri("https://tiles.example/a/poles.pmtiles?X-Amz-Signature=abc#frag"))
            .Should().Be("https://tiles.example/a/poles.pmtiles");
    }
}
