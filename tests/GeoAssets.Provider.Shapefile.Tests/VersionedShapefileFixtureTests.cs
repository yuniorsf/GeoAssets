using System.Globalization;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Testing.ProviderFixtures;
using Xunit;

namespace GeoAssets.Provider.Shapefile.Tests;

/// <summary>
/// XD01-529 — the <c>shapefile</c> plugin's import of the versioned fixture <c>poles-sirgas2000-utm24s.zip</c>
/// (<c>tests/fixtures/providers/</c>): a SIRGAS 2000 / UTM 24S point set with a UTF-8 <c>.cpg</c>, reprojected by its
/// <c>.prj</c> to WGS84 within a centimetre of where the poles are. Run natively and by
/// <c>scripts/test-providers-linux.sh</c> in a Linux container (macOS-vs-Linux drift). The DBF's numeric attributes are
/// turned to text with the process's current culture — pinned to the invariant culture here, and characterised under
/// pt-BR by <see cref="ANumericAttribute_IsTextInTheCurrentCulture"/>.
/// </summary>
public sealed class VersionedShapefileFixtureTests
{
    /// <summary>A centimetre or so, in degrees: the UTM coordinates were rounded to the millimetre when the set was written.</summary>
    private const double Centimetre = 1e-7;

    [Fact]
    public async Task TheVersionedArchive_ImportsEveryPole_ReprojectedToWgs84_WithItsAttributes()
    {
        var features = await WithCultureAsync(CultureInfo.InvariantCulture, ImportAsync);

        features.Should().HaveCount(ProviderFixtureDataset.Poles.Count);
        foreach (var (feature, pole) in features.Zip(ProviderFixtureDataset.Poles))
        {
            feature.Properties.CustomAttributes.Should().Contain("ID", pole.Id).And.Contain("MATERIAL", pole.Material).And.Contain("HEIGHT", pole.Height);
            feature.Properties.Name.Should().Be(pole.Name, "NAME is the name field and the .cpg says UTF-8");
            feature.Properties.AssetTypeId.Should().Be(AssetType.Point.Id.ToString());
            var coordinate = feature.Geometry!.NtsGeometry.Coordinate;
            coordinate.X.Should().BeApproximately(pole.Lon, Centimetre, "{0}'s longitude", pole.Id);
            coordinate.Y.Should().BeApproximately(pole.Lat, Centimetre, "{0}'s latitude", pole.Id);
        }
    }

    [Fact]
    public async Task ANumericAttribute_IsTextInTheCurrentCulture()
    {
        var features = await WithCultureAsync(new CultureInfo("pt-BR"), ImportAsync);

        features[0].Properties.CustomAttributes["HEIGHT"].Should().Be("11,5", "the DBF value is formatted with the current culture (reported by XD01-529)");
    }

    private static async Task<IReadOnlyList<GeoFeature>> ImportAsync()
    {
        var config = new ProviderConfig();
        config.Set("name", "fixture");
        config.Set("archive_content", Convert.ToBase64String(
            await File.ReadAllBytesAsync(ProviderFixtureDataset.Verified(ProviderFixtureDataset.ShapefileArchive))));

        IAssetProvider provider = await new ShapefileProviderPlugin().CreateAsync(config, null!);
        return provider.GetAll();
    }

    private static async Task<T> WithCultureAsync<T>(CultureInfo culture, Func<Task<T>> action)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = culture;
        try
        {
            return await action();
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
