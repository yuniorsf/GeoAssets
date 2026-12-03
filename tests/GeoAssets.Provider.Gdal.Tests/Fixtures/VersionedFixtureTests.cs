using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Rendering;
using GeoAssets.Core.VectorFiles;
using GeoAssets.Provider.Gdal.VectorFiles;
using GeoAssets.Provider.PMTiles;
using GeoAssets.Provider.PMTiles.Mvt;
using GeoAssets.Testing.ProviderFixtures;
using Xunit;

namespace GeoAssets.Provider.Gdal.Tests.Fixtures;

/// <summary>
/// XD01-529 — the native GDAL formats against the versioned fixture datasets (<c>tests/fixtures/providers/</c>, written once
/// by these very writers on macOS arm64, GDAL 3.13.3): each file is read as committed, and the same dataset written again
/// here reads back the same — FlatGeobuf, GeoParquet and the PMTiles archive (<see cref="OgrPMTilesArchiveWriter"/>) tile
/// for tile. Run natively and by <c>scripts/test-providers-linux.sh</c> in a Linux container, these catch macOS-vs-Linux
/// drift of the bundled native runtime.
/// </summary>
public sealed class VersionedFixtureTests : IDisposable
{
    private const double Exact = 1e-12;

    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Theory]
    [InlineData(ProviderFixtureDataset.FlatGeobuf)]
    [InlineData(ProviderFixtureDataset.GeoParquet)]
    [InlineData(ProviderFixtureDataset.PMTiles)]
    [InlineData(ProviderFixtureDataset.ShapefileArchive)]
    public void EveryFixture_IsTheVersionedOne(string fileName)
    {
        var verify = () => ProviderFixtureDataset.Verified(fileName);

        verify.Should().NotThrow();
    }

    /// <summary>The order a file holds the poles in: GeoParquet the input's; FlatGeobuf, written with its spatial index, along
    /// its packed Hilbert R-tree — itself a check that both platforms sort alike.</summary>
    private const bool InputOrder = false;

    private const bool HilbertOrder = true;

    [Theory]
    [InlineData(VectorFileFormat.FlatGeobuf, ProviderFixtureDataset.FlatGeobuf, HilbertOrder)]
    [InlineData(VectorFileFormat.GeoParquet, ProviderFixtureDataset.GeoParquet, InputOrder)]
    public void TheReader_ReadsTheVersionedFile_PoleForPole(VectorFileFormat format, string fileName, bool hilbertOrder)
    {
        var page = new OgrVectorFileReader().ReadPage(
            new VectorFileReadRequest(ProviderFixtureDataset.Verified(fileName), format), CancellationToken.None);

        page.TotalCount.Should().Be(ProviderFixtureDataset.Poles.Count);
        page.NextOffset.Should().BeNull();
        ShouldBeTheDataset(page.Features, hilbertOrder);
    }

    [Theory]
    [InlineData(VectorFileFormat.FlatGeobuf, HilbertOrder)]
    [InlineData(VectorFileFormat.GeoParquet, InputOrder)]
    public async Task TheWriter_WritesTheDataset_AsTheVersionedFileHoldsIt(VectorFileFormat format, bool hilbertOrder)
    {
        var path = _directory.File("rewritten" + OgrVectorFileWriter.Extension(format));

        var result = await new OgrVectorFileWriter().WriteAsync(path, new VectorFileWriteRequest(format), Stream(), CancellationToken.None);

        result.FeaturesWritten.Should().Be(ProviderFixtureDataset.Poles.Count);
        ShouldBeTheDataset(new OgrVectorFileReader().ReadPage(new VectorFileReadRequest(path, format), CancellationToken.None).Features, hilbertOrder);
    }

    [Fact]
    public async Task TheVersionedArchive_IsReadByTheManagedReader_AtEveryZoom()
    {
        using var archive = await PMTilesArchive.OpenAsync(ProviderFixtureDataset.Verified(ProviderFixtureDataset.PMTiles), CancellationToken.None);

        archive.Header.Version.Should().Be(PMTilesHeader.SupportedVersion);
        archive.Header.TileType.Should().Be(PMTilesTileType.Mvt);
        archive.Header.MinZoom.Should().Be(ProviderFixtureDataset.PMTilesMinZoom);
        archive.Header.MaxZoom.Should().Be(ProviderFixtureDataset.PMTilesMaxZoom);
        archive.VectorLayerIds.Should().Equal(ProviderFixtureDataset.PoleLayerName);
        for (var zoom = ProviderFixtureDataset.PMTilesMinZoom; zoom <= ProviderFixtureDataset.PMTilesMaxZoom; zoom++)
        {
            for (var i = 0; i < ProviderFixtureDataset.Poles.Count; i++)
            {
                var pole = ProviderFixtureDataset.Poles[i];
                var layer = (await DecodeAsync(archive, TileAddress.Containing(pole.Lon, pole.Lat, zoom))).Should().ContainSingle().Subject;
                layer.Name.Should().Be(ProviderFixtureDataset.PoleLayerName);
                var feature = layer.Features.Should().ContainSingle(f => f.Id == (ulong)(i + 1), "{0} at zoom {1}", pole.Id, zoom).Subject;
                feature.GeometryType.Should().Be(MvtGeometryType.Point);
                feature.Properties.Should().Contain("id", pole.Id).And.Contain("name", pole.Name)
                    .And.Contain("material", pole.Material).And.Contain("height", pole.Height);
            }
        }
    }

    [Fact]
    public async Task TheArchiveWriter_WritesTheSameTiles_AsTheVersionedArchive()
    {
        var path = _directory.File("rewritten" + OgrPMTilesArchiveWriter.Extension);

        var result = await new OgrPMTilesArchiveWriter().WriteAsync(path, ArchiveRequest(), Stream(), CancellationToken.None);

        result.FeaturesWritten.Should().Be(ProviderFixtureDataset.Poles.Count);
        using var versioned = await PMTilesArchive.OpenAsync(ProviderFixtureDataset.Verified(ProviderFixtureDataset.PMTiles), CancellationToken.None);
        using var rewritten = await PMTilesArchive.OpenAsync(path, CancellationToken.None);
        rewritten.Header.Should().BeEquivalentTo(versioned.Header, o => o.Including(h => h.MinZoom).Including(h => h.MaxZoom)
            .Including(h => h.TileType).Including(h => h.TileCompression).Including(h => h.AddressedTilesCount));
        foreach (var tile in TilesOfThePoles())
            Describe(await DecodeAsync(rewritten, tile)).Should().Equal(Describe(await DecodeAsync(versioned, tile)), "tile {0}", tile);
    }

    private static VectorTileArchiveWriteRequest ArchiveRequest() =>
        new(ProviderFixtureDataset.PMTilesMinZoom, ProviderFixtureDataset.PMTilesMaxZoom)
        {
            LayerNames = new Dictionary<string, string>(StringComparer.Ordinal) { [ProviderFixtureDataset.PoleAssetTypeId] = ProviderFixtureDataset.PoleLayerName },
        };

    private static IEnumerable<TileAddress> TilesOfThePoles() =>
        Enumerable.Range(ProviderFixtureDataset.PMTilesMinZoom, ProviderFixtureDataset.PMTilesMaxZoom - ProviderFixtureDataset.PMTilesMinZoom + 1)
            .SelectMany(zoom => ProviderFixtureDataset.Poles.Select(p => TileAddress.Containing(p.Lon, p.Lat, zoom)))
            .Distinct();

    /// <summary>A decoded tile as comparable lines: layer, extent, and each feature's id, type, vertices and properties.</summary>
    private static List<string> Describe(IReadOnlyList<MvtLayer> layers) =>
    [
        .. layers.SelectMany(layer => layer.Features
            .OrderBy(f => f.Id)
            .Select(f => $"{layer.Name}/{layer.Extent} #{f.Id} {f.GeometryType} "
                + string.Join(" | ", f.Parts.Select(part => string.Join(" ", part.Select(p => $"{p.X},{p.Y}"))))
                + " {" + string.Join(", ", f.Properties.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}")) + "}")),
    ];

    private static async Task<IReadOnlyList<MvtLayer>> DecodeAsync(PMTilesArchive archive, TileAddress tile)
    {
        var stored = await archive.GetTileAsync(tile, CancellationToken.None);
        stored.Should().NotBeNull("the archive has tile {0}", tile);
        var bytes = PMTilesCodec.Decompress(stored, PMTilesCodec.Resolve(archive.Header.TileCompression, stored), PMTilesArchive.MaxTileBytes);
        return MvtTileDecoder.Decode(bytes, int.MaxValue);
    }

    private static void ShouldBeTheDataset(IReadOnlyList<GeoFeature> features, bool hilbertOrder)
    {
        var ids = ProviderFixtureDataset.Poles.Select(p => p.Id);
        features.Select(f => f.Id).Should().Equal(hilbertOrder ? ids.Reverse() : ids);
        foreach (var feature in features)
        {
            var pole = ProviderFixtureDataset.Poles.Single(p => string.Equals(p.Id, feature.Id, StringComparison.Ordinal));
            feature.Properties.Name.Should().Be(pole.Name);
            feature.Properties.CustomAttributes.Should().Contain("material", pole.Material).And.Contain("height", pole.Height);
            var point = feature.Geometry.Should().BeOfType<GeoPoint>().Subject;
            point.Coordinates[0].Should().BeApproximately(pole.Lon, Exact);
            point.Coordinates[1].Should().BeApproximately(pole.Lat, Exact);
        }
    }

    private static async IAsyncEnumerable<GeoFeature> Stream()
    {
        foreach (var pole in ProviderFixtureDataset.Poles)
        {
            await Task.Yield();
            yield return new GeoFeature
            {
                Id = pole.Id,
                Geometry = new GeoPoint(pole.Lon, pole.Lat),
                Properties = new GeoFeatureProperties
                {
                    Name = pole.Name,
                    AssetTypeId = ProviderFixtureDataset.PoleAssetTypeId,
                    CustomAttributes = new Dictionary<string, string>(StringComparer.Ordinal) { ["material"] = pole.Material, ["height"] = pole.Height },
                },
            };
        }
    }
}
