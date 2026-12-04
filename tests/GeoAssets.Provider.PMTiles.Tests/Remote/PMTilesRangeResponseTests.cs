using FluentAssertions;
using GeoAssets.Provider.PMTiles.Remote;
using Xunit;

namespace GeoAssets.Provider.PMTiles.Tests.Remote;

/// <summary>XD01-549 — the checks of a 206 answer to one range request: its <c>Content-Range</c> and its body's length.</summary>
public sealed class PMTilesRangeResponseTests
{
    private const string Archive = "https://tiles.example/poles.pmtiles";

    [Theory]
    [InlineData(0UL, 100, "bytes 0-99/5000", 100, 5000L)]
    [InlineData(4000UL, 1000, "bytes 4000-4999/5000", 1000, 5000L)]
    [InlineData(10UL, 1, "BYTES 10-10/11", 1, 11L)]
    public void TheRequestedRange_IsServed(ulong offset, int length, string contentRange, int body, long complete)
    {
        PMTilesRangeResponse.Validate(offset, length, head: false, contentRange, Archive)
            .Should().Be(new PMTilesServedRange(body, complete));
    }

    [Fact]
    public void TheHeadRead_OfAnArchiveShorterThanTheRequest_IsServedWhole()
    {
        PMTilesRangeResponse.Validate(0, 16_384, head: true, "bytes 0-9999/10000", Archive)
            .Should().Be(new PMTilesServedRange(10_000, 10_000));
    }

    [Fact]
    public void ALaterRead_PastTheArchivesEnd_IsACorruptArchive()
    {
        var act = () => PMTilesRangeResponse.Validate(9_000, 2_000, head: false, "bytes 9000-9999/10000", Archive);

        act.Should().Throw<PMTilesFormatException>().WithMessage("*ends before byte 11000*");
    }

    [Theory]
    [InlineData(null, "*no Content-Range*")]
    [InlineData("", "*no Content-Range*")]
    [InlineData("bytes */5000", "*not a byte range*")]
    [InlineData("items 0-99/5000", "*not a byte range*")]
    [InlineData("garbage", "*not a byte range*")]
    [InlineData("bytes 0-99/*", "*doesn't give the archive's length*")]
    [InlineData("bytes 1-100/5000", "*not the requested bytes 0-99*")]
    [InlineData("bytes 0-199/5000", "*not the requested bytes 0-99*")]
    [InlineData("bytes 0-49/5000", "*shorter than the requested bytes 0-99*")]
    [InlineData("bytes 0-99/50", "*not a byte range*")]
    [InlineData("bytes 99-0/5000", "*not a byte range*")]
    public void AnythingElse_IsAnInvalidContentRange(string? contentRange, string message)
    {
        var act = () => PMTilesRangeResponse.Validate(0, 100, head: false, contentRange, Archive);

        act.Should().Throw<PMTilesRemoteException>()
            .Where(e => e.Reason == PMTilesRemoteFailure.InvalidContentRange)
            .WithMessage(message)
            .WithMessage($"*'{Archive}'*");
    }

    [Fact]
    public void AShortHeadRead_ThatIsNotTheArchivesEnd_IsInvalid()
    {
        var act = () => PMTilesRangeResponse.Validate(0, 16_384, head: true, "bytes 0-99/10000", Archive);

        act.Should().Throw<PMTilesRemoteException>().Where(e => e.Reason == PMTilesRemoteFailure.InvalidContentRange);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(100L)]
    public void ABodyAsLongAsItsRange_OrOfUnknownLength_Passes(long? contentLength)
    {
        var act = () => PMTilesRangeResponse.CheckBodyLength(contentLength, 100, Archive);

        act.Should().NotThrow();
    }

    [Fact]
    public void AShorterBody_IsTruncated()
    {
        var act = () => PMTilesRangeResponse.CheckBodyLength(60, 100, Archive);

        act.Should().Throw<PMTilesRemoteException>()
            .Where(e => e.Reason == PMTilesRemoteFailure.Truncated)
            .WithMessage("*60 of the 100 bytes*");
    }

    [Fact]
    public void ALongerBody_IsAnInvalidRange()
    {
        var act = () => PMTilesRangeResponse.CheckBodyLength(160, 100, Archive);

        act.Should().Throw<PMTilesRemoteException>().Where(e => e.Reason == PMTilesRemoteFailure.InvalidContentRange);
    }
}
