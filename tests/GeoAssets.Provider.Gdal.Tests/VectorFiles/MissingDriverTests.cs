using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.VectorFiles;
using GeoAssets.Provider.Gdal.VectorFiles;
using OSGeo.OGR;
using Xunit;

namespace GeoAssets.Provider.Gdal.Tests.VectorFiles;

/// <summary>
/// A format whose GDAL driver is missing is a typed error when used, never at startup: <see cref="OgrVectorFileReader"/>,
/// <see cref="OgrVectorFileWriter"/> and <see cref="OgrPMTilesArchiveWriter"/>, each with its driver deregistered for the
/// length of one test.
/// <para>
/// GDAL's driver registry is process-wide: while a driver is deregistered, every other test of this assembly that uses it
/// — the FlatGeobuf/GeoParquet reader and writer, the PMTiles archive writer, the versioned fixtures — would find it
/// missing (XD01-612). So this class is its own collection with parallelization disabled, which xUnit runs only after
/// every parallel collection has finished, one test at a time: no other test can observe a deregistration. A test that
/// deregisters a GDAL driver belongs here and nowhere else.
/// </para>
/// </summary>
[CollectionDefinition(CollectionName, DisableParallelization = true)]
[Collection(CollectionName)]
public sealed class MissingDriverTests : IDisposable
{
    private const string CollectionName = "GdalDriverRegistry";

    private readonly TempDirectory _directory = new();

    /// <summary>GDAL registers its drivers when initialized: a driver can be looked up — and deregistered — only after that,
    /// whichever test of the assembly happens to run first.</summary>
    public MissingDriverTests() => GdalNativeInitializer.EnsureInitialized();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void TheReader_ThrowsATypedError_WhenTheParquetDriverIsMissing()
    {
        var reader = new OgrVectorFileReader();
        var path = TestVectorFiles.Write(_directory.Path, VectorFileFormat.GeoParquet, 1);
        using var driver = Ogr.GetDriverByName("Parquet");
        driver.Deregister();
        try
        {
            reader.IsAvailable(VectorFileFormat.GeoParquet).Should().BeFalse();
            var act = () => reader.ReadPage(new VectorFileReadRequest(path, VectorFileFormat.GeoParquet), CancellationToken.None);

            act.Should().Throw<VectorFileFormatUnavailableException>()
                .Where(ex => ex.Format == VectorFileFormat.GeoParquet)
                .WithMessage("*'Parquet' driver*");
        }
        finally
        {
            driver.Register();
        }
    }

    [Fact]
    public async Task TheWriter_ThrowsATypedError_WhenTheParquetDriverIsMissing()
    {
        var writer = new OgrVectorFileWriter();
        using var driver = Ogr.GetDriverByName("Parquet");
        driver.Deregister();
        try
        {
            writer.IsAvailable(VectorFileFormat.GeoParquet).Should().BeFalse();
            var act = () => writer.WriteAsync(
                _directory.File("export" + OgrVectorFileWriter.Extension(VectorFileFormat.GeoParquet)),
                new VectorFileWriteRequest(VectorFileFormat.GeoParquet), Stream(), CancellationToken.None);

            (await act.Should().ThrowAsync<VectorFileFormatUnavailableException>())
                .Where(ex => ex.Format == VectorFileFormat.GeoParquet)
                .WithMessage("*'Parquet' driver*");
        }
        finally
        {
            driver.Register();
        }
    }

    [Fact]
    public async Task TheArchiveWriter_ThrowsATypedError_WhenThePMTilesDriverIsMissing()
    {
        var writer = new OgrPMTilesArchiveWriter();
        using var driver = Ogr.GetDriverByName(OgrPMTilesArchiveWriter.DriverName);
        driver.Deregister();
        try
        {
            writer.IsAvailable.Should().BeFalse();
            var act = () => writer.WriteAsync(
                _directory.File("export" + OgrPMTilesArchiveWriter.Extension), new VectorTileArchiveWriteRequest(), Stream(), CancellationToken.None);

            await act.Should().ThrowAsync<VectorTileArchiveUnavailableException>().WithMessage("*'PMTiles' driver*");
        }
        finally
        {
            driver.Register();
        }
    }

    private static async IAsyncEnumerable<GeoFeature> Stream()
    {
        await Task.Yield();
        yield return new GeoFeature { Id = "a", Geometry = new GeoPoint(-38.5, -12.9), Properties = new GeoFeatureProperties() };
    }
}
