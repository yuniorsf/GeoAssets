using System.Net;
using FluentAssertions;
using GeoAssets.Core.Providers;
using GeoAssets.Provider.PMTiles.Remote;
using Xunit;

namespace GeoAssets.Provider.PMTiles.Tests.Remote;

/// <summary>
/// XD01-588 — a <see cref="PMTilesRemoteException"/> is Core's <see cref="IRemoteFileFailure"/>: each
/// <see cref="PMTilesRemoteFailure"/> has its own stable code (what the connect form localizes it by) and its status.
/// </summary>
public sealed class PMTilesRemoteFailureCodeTests
{
    [Theory]
    [InlineData(PMTilesRemoteFailure.RangeIgnored, "rangeIgnored")]
    [InlineData(PMTilesRemoteFailure.RangeNotSatisfiable, "rangeNotSatisfiable")]
    [InlineData(PMTilesRemoteFailure.InvalidContentRange, "invalidContentRange")]
    [InlineData(PMTilesRemoteFailure.Truncated, "truncated")]
    [InlineData(PMTilesRemoteFailure.ArchiveChanged, "archiveChanged")]
    [InlineData(PMTilesRemoteFailure.Timeout, "timeout")]
    [InlineData(PMTilesRemoteFailure.HttpStatus, "httpStatus")]
    [InlineData(PMTilesRemoteFailure.Unreachable, "unreachable")]
    public void EachReason_HasItsCode(PMTilesRemoteFailure reason, string code)
    {
        var failure = new PMTilesRemoteException(reason, "message", HttpStatusCode.Forbidden);

        failure.Should().BeAssignableTo<IRemoteFileFailure>();
        failure.FailureCode.Should().Be(code);
        failure.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public void EveryReason_HasADistinctCode()
    {
        var codes = Enum.GetValues<PMTilesRemoteFailure>().Select(r => new PMTilesRemoteException(r, "message").FailureCode).ToList();

        codes.Should().OnlyHaveUniqueItems().And.NotContain("unknown");
    }
}
