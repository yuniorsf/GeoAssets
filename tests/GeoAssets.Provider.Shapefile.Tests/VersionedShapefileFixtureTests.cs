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
/// turned to invariant text whatever the machine's culture (XD01-546) — checked under comma-decimal and other-grouping
/// cultures by <see cref="TheImport_IsTheSame_InAnyCulture"/>.
/// </summary>
public sealed class VersionedShapefileFixtureTests
{
    /// <summary>A centimetre or so, in degrees: the UTM coordinates were rounded to the millimetre when the set was written.</summary>
    private const double Centimetre = 1e-7;

    [Fact]
    public async Task TheVersionedArchive_ImportsEveryPole_ReprojectedToWgs84_WithItsAttributes()
    {
        IReadOnlyList<GeoFeature> features;
        using (CultureScope.Use(CultureInfo.InvariantCulture))
            features = await ImportAsync();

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

    [Theory]
    [InlineData("pt-BR")]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    [InlineData("de-CH")]
    public async Task TheImport_IsTheSame_InAnyCulture(string cultureName)
    {
        IReadOnlyList<GeoFeature> invariant;
        using (CultureScope.Use(CultureInfo.InvariantCulture))
            invariant = await ImportAsync();

        var culture = new CultureInfo(cultureName);
        IReadOnlyList<GeoFeature> features;
        using (CultureScope.Use(culture))
        {
            (1234567.5).ToString("N1", CultureInfo.CurrentCulture).Should().NotBe("1,234,567.5", "the test must really run under {0}'s separators", cultureName);
            features = await ImportAsync();
        }

        features.Select(f => (f.Properties.Name, f.Properties.CustomAttributes)).Should().BeEquivalentTo(
            invariant.Select(f => (f.Properties.Name, f.Properties.CustomAttributes)),
            options => options.WithStrictOrdering(),
            "a DBF value must not depend on the machine's culture (XD01-546)");
        features[0].Properties.CustomAttributes["HEIGHT"].Should().Be(ProviderFixtureDataset.Poles[0].Height);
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
}
