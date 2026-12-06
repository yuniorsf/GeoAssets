using FluentAssertions;
using GeoAssets.Core.Rendering;
using GeoAssets.Provider.PMTiles;
using GeoAssets.Provider.PMTiles.Remote;
using GeoAssets.Provider.PMTiles.Tests;
using GeoAssets.Testing.ProviderFixtures;
using Xunit;

namespace GeoAssets.Provider.Integration.Tests.Wire;

/// <summary>
/// XD01-588 — the kernel's keyed PMTiles source from a URL (<c>GeoAssets:Gdal:PMTiles:{id}:Path</c> = <c>https://…</c>:
/// the <c>gdal-cloud-native</c> module registers <see cref="PMTilesVectorTileSource"/> over the URL, which
/// <c>KeyedTileSources</c> serves at <c>/tiles/sources/{id}/{v}/…</c>): over the wire, against the versioned fixture served by
/// <see cref="PMTilesRangeResponder"/>, it describes itself and serves exactly the tiles the local file's source does;
/// its <c>{v}</c> follows the archive's <c>ETag</c>/<c>Last-Modified</c>/length — the same until a read finds the archive
/// replaced, then the new archive's, with the new archive's tiles; and a failed open is tried again.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Providers")]
public sealed class PMTilesRemoteKeyedSourceWireTests : IDisposable
{
    private readonly string _fixture = ProviderFixtureDataset.Verified(ProviderFixtureDataset.PMTiles);
    private readonly PMTilesRangeResponder _responder;
    private readonly HttpClient _http = new() { Timeout = WireStubs.ClientTimeout };

    public PMTilesRemoteKeyedSourceWireTests() => _responder = new PMTilesRangeResponder(File.ReadAllBytes(_fixture));

    public void Dispose()
    {
        _responder.Dispose();
        _http.Dispose();
    }

    private PMTilesVectorTileSource RemoteSource() =>
        new(_responder.Url, new PMTilesRemoteOptions { HttpClient = _http, RequestTimeout = WireStubs.ClientTimeout });

    private static IEnumerable<TileAddress> TilesOfThePoles() =>
        Enumerable.Range(ProviderFixtureDataset.PMTilesMinZoom, ProviderFixtureDataset.PMTilesMaxZoom - ProviderFixtureDataset.PMTilesMinZoom + 1)
            .SelectMany(zoom => ProviderFixtureDataset.Poles.Select(p => TileAddress.Containing(p.Lon, p.Lat, zoom)))
            .Distinct();

    private static TileRequest Request(TileSourceDescription description, TileAddress tile) =>
        new(new TileLayerSet("basemap", description.LayerIds), tile);

    [Fact]
    public async Task ARemoteKeyedSource_DescribesAndServesTheSameTiles_AsTheLocalFile()
    {
        using var local = new PMTilesVectorTileSource(_fixture);
        using var remote = RemoteSource();

        var remoteDescription = await remote.DescribeAsync(CancellationToken.None);
        var localDescription = await local.DescribeAsync(CancellationToken.None);

        remote.IsRemote.Should().BeTrue();
        remoteDescription.LayerIds.Should().Equal(localDescription.LayerIds);
        (remoteDescription.MinZoom, remoteDescription.MaxZoom).Should().Be((localDescription.MinZoom, localDescription.MaxZoom));
        remoteDescription.Bounds.Should().Be(localDescription.Bounds);
        remoteDescription.Version.Should().MatchRegex("^[0-9a-f]{16}$", "{v} is a tile key segment");
        TileKeySegment.IsValid(remoteDescription.Version).Should().BeTrue();

        var tiles = TilesOfThePoles().ToList();
        foreach (var tile in tiles)
        {
            var served = await remote.GetVectorTileAsync(Request(remoteDescription, tile), CancellationToken.None);
            var expected = await local.GetVectorTileAsync(Request(localDescription, tile), CancellationToken.None);

            served.IsEmpty.Should().BeFalse("the archive has tile {0}", tile);
            served.Content.ToArray().Should().Equal(expected.Content.ToArray(), "tile {0}", tile);
            served.ContentEncoding.Should().Be(expected.ContentEncoding);
            served.ContentType.Should().Be(expected.ContentType);
        }

        _responder.Requests.Should().HaveCount(1 + tiles.Count, "one head read, then one Range request per tile; describing asks nothing");
        _responder.Requests.Should().OnlyContain(r => r.Authorization == null, "the keyed source's client is anonymous");
    }

    [Fact]
    public async Task ItsVersion_ChangesWhenTheArchiveIsReplaced_AndTheNewArchivesTilesAreServed()
    {
        using var remote = RemoteSource();
        var before = await remote.DescribeAsync(CancellationToken.None);
        var replacementTile = PMTilesTestArchive.Gzip(TestVectorTile.Encode("roads"));
        var replacement = new PMTilesTestArchive { MetadataJson = """{"vector_layers":[{"id":"roads"}]}""", MaxZoom = 10 }
            .Add(new TileAddress(0, 0, 0), replacementTile)
            .Build();

        _responder.Archive = replacement;
        _responder.ETag = "\"poles-v2\"";
        _responder.LastModified = _responder.LastModified.AddHours(1);
        var requests = _responder.Requests.Count;

        (await remote.DescribeAsync(CancellationToken.None)).Should().BeSameAs(before, "describing asks the server nothing");
        _responder.Requests.Should().HaveCount(requests);

        var stale = () => remote.GetVectorTileAsync(Request(before, new TileAddress(0, 0, 0)), CancellationToken.None);
        (await stale.Should().ThrowAsync<PMTilesRemoteException>()).Which.Reason
            .Should().BeOneOf(PMTilesRemoteFailure.ArchiveChanged, PMTilesRemoteFailure.RangeNotSatisfiable);

        var after = await remote.DescribeAsync(CancellationToken.None);
        after.Version.Should().NotBe(before.Version);
        after.LayerIds.Should().Equal("roads");
        var served = await remote.GetVectorTileAsync(Request(after, new TileAddress(0, 0, 0)), CancellationToken.None);
        served.Content.ToArray().Should().Equal(replacementTile, "the reopened source reads the new archive");
    }

    [Fact]
    public async Task ANewETagAlone_IsANewVersion_DetectedByTheNextRead()
    {
        using var remote = RemoteSource();
        var before = await remote.DescribeAsync(CancellationToken.None);
        var tile = TilesOfThePoles().First();
        var expected = await remote.GetVectorTileAsync(Request(before, tile), CancellationToken.None);

        _responder.ETag = "\"poles-v1-republished\"";

        var stale = () => remote.GetVectorTileAsync(Request(before, tile), CancellationToken.None);
        (await stale.Should().ThrowAsync<PMTilesRemoteException>()).Which.Reason.Should().Be(PMTilesRemoteFailure.ArchiveChanged);

        var after = await remote.DescribeAsync(CancellationToken.None);
        after.Version.Should().NotBe(before.Version);
        (await remote.GetVectorTileAsync(Request(after, tile), CancellationToken.None)).Content.ToArray()
            .Should().Equal(expected.Content.ToArray());
    }

    [Fact]
    public async Task AFailedOpen_IsTriedAgain_ByTheNextRequest()
    {
        using var remote = RemoteSource();
        _responder.Fault = RangeFault.IgnoreRange;

        var describe = () => remote.DescribeAsync(CancellationToken.None);
        (await describe.Should().ThrowAsync<PMTilesRemoteException>()).Which.Reason.Should().Be(PMTilesRemoteFailure.RangeIgnored);

        _responder.Fault = RangeFault.None;

        (await remote.DescribeAsync(CancellationToken.None)).LayerIds.Should().NotBeEmpty("a remote archive's open isn't failed for good");
    }
}
