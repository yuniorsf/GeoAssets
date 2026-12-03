using System.Security.Cryptography;

namespace GeoAssets.Testing.ProviderFixtures;

/// <summary>
/// The versioned provider fixture datasets of <c>tests/fixtures/providers/</c> (XD01-529; provenance in its README): five
/// poles in Salvador written once as FlatGeobuf, GeoParquet and PMTiles by GeoAssets.Provider.Gdal's own writers and as a
/// SIRGAS 2000 / UTM 24S shapefile set by OGR, each pinned by <c>SHA256SUMS</c>. Linked into the test projects that read
/// them (GeoAssets.Provider.Gdal.Tests, GeoAssets.Provider.Shapefile.Tests), which copy the folder next to their assembly.
/// </summary>
internal static class ProviderFixtureDataset
{
    /// <summary>The asset type of every pole, and its layer name in <c>poles.pmtiles</c>.</summary>
    public const string PoleAssetTypeId = "11111111-1111-1111-1111-111111111111";

    public const string PoleLayerName = "poles";

    public const string FlatGeobuf = "poles.fgb";
    public const string GeoParquet = "poles.parquet";
    public const string PMTiles = "poles.pmtiles";
    public const string ShapefileArchive = "poles-sirgas2000-utm24s.zip";

    /// <summary>The zooms <c>poles.pmtiles</c> holds.</summary>
    public const int PMTilesMinZoom = 0;

    public const int PMTilesMaxZoom = 10;

    /// <summary>The poles, in their order in every file.</summary>
    public static IReadOnlyList<FixturePole> Poles { get; } =
    [
        new("pole-1", "Poste 1", -38.5108, -12.9711, "concreto", "11.5"),
        new("pole-2", "Poste São Joaquim", -38.5023, -12.9654, "madeira", "9"),
        new("pole-3", "Poste 3", -38.4871, -12.9802, "concreto", "12"),
        new("pole-4", "Poste 4", -38.4655, -12.9930, "aço", "10.5"),
        new("pole-5", "Poste 5", -38.4419, -13.0057, "concreto", "11"),
    ];

    /// <summary>The folder the fixtures are copied to beside the test assembly.</summary>
    public static string Directory { get; } = Path.Combine(AppContext.BaseDirectory, "fixtures", "providers");

    /// <summary>The path of fixture <paramref name="fileName"/>, once its SHA-256 matched <c>SHA256SUMS</c>.</summary>
    /// <exception cref="InvalidDataException">The file is not the versioned one.</exception>
    public static string Verified(string fileName)
    {
        var path = Path.Combine(Directory, fileName);
        var expected = File.ReadAllLines(Path.Combine(Directory, "SHA256SUMS"))
            .Select(line => line.Split("  ", 2))
            .Single(parts => string.Equals(parts[1], fileName, StringComparison.Ordinal))[0];
        using var file = File.OpenRead(path);
        var actual = Convert.ToHexStringLower(SHA256.HashData(file));
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
            throw new InvalidDataException($"{fileName} is not the versioned fixture: SHA-256 {actual}, SHA256SUMS says {expected}.");
        return path;
    }

    /// <summary>One fixture pole: WGS84 lon/lat, its material and height (written as text, invariant culture).</summary>
    internal sealed record FixturePole(string Id, string Name, double Lon, double Lat, string Material, string Height);
}
