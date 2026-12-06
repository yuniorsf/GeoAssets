using FluentAssertions;
using GeoAssets.Core.Providers;
using Xunit;

namespace GeoAssets.Core.Tests.Providers;

/// <summary>XD01-588 — the URLs a file is read in place from, shared by the connect form and the PMTiles reader.</summary>
public sealed class RemoteFileUrlTests
{
    [Theory]
    [InlineData("https://tiles.example/poles.pmtiles")]
    [InlineData("  https://tiles.example/a/poles.pmtiles?sig=abc  ")]
    [InlineData("http://localhost:5000/poles.pmtiles")]
    [InlineData("http://127.0.0.1/poles.pmtiles")]
    [InlineData("http://[::1]:8080/poles.pmtiles")]
    public void AnHttpsUrl_OrHttpOnLoopback_IsAccepted(string value)
    {
        RemoteFileUrl.Check(value, out var url).Should().Be(RemoteFileUrlProblem.None);
        url!.OriginalString.Should().Be(value?.Trim());
        RemoteFileUrl.IsUrl(value).Should().BeTrue();
    }

    [Theory]
    [InlineData("http://tiles.example/poles.pmtiles", RemoteFileUrlProblem.NotSecure)]
    [InlineData("http://10.0.0.5/poles.pmtiles", RemoteFileUrlProblem.NotSecure)]
    [InlineData("https://user:secret@tiles.example/poles.pmtiles", RemoteFileUrlProblem.Credentials)]
    [InlineData("https://user@tiles.example/poles.pmtiles", RemoteFileUrlProblem.Credentials)]
    [InlineData("/data/poles.pmtiles", RemoteFileUrlProblem.NotAUrl)]
    [InlineData("ftp://tiles.example/poles.pmtiles", RemoteFileUrlProblem.NotAUrl)]
    [InlineData("tiles.example/poles.pmtiles", RemoteFileUrlProblem.NotAUrl)]
    [InlineData("", RemoteFileUrlProblem.NotAUrl)]
    [InlineData(null, RemoteFileUrlProblem.NotAUrl)]
    public void AnythingElse_IsRefused_WithItsReason(string? value, RemoteFileUrlProblem problem)
    {
        RemoteFileUrl.Check(value, out var url).Should().Be(problem);
        (url is null).Should().Be(problem == RemoteFileUrlProblem.NotAUrl);
    }

    [Fact]
    public void ARelativeUri_IsNotSecure()
    {
        RemoteFileUrl.Check(new Uri("poles.pmtiles", UriKind.Relative)).Should().Be(RemoteFileUrlProblem.NotSecure);
    }
}
