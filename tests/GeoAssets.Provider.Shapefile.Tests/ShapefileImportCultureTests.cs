using System.Globalization;
using System.IO.Compression;
using FluentAssertions;
using GeoAssets.Core.Bdgd;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using NetTopologySuite.Features;
using NetTopologySuite.Geometries;
using NetTopologySuite.IO;
using Xunit;

namespace GeoAssets.Provider.Shapefile.Tests;

/// <summary>
/// XD01-546 — the <c>shapefile</c> plugin turns every DBF value into the same text whatever the machine's culture:
/// numbers in the invariant culture (no decimal comma, no digit grouping), dates as ISO 8601, logicals as before.
/// The archive is written under the invariant culture and imported under each culture in turn — by the plugin and by
/// <see cref="BdgdPonnotImportService"/> (the Web's <c>AddGeoAssetsShapefileTools()</c>), whose schema wants numbers.
/// </summary>
public sealed class ShapefileImportCultureTests
{
    private const string Synthetic = "synthetic";

    private static readonly GeometryFactory Factory = new(new PrecisionModel(), 4326);

    [Theory]
    [InlineData("")]
    [InlineData("pt-BR")]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    [InlineData("de-CH")]
    [InlineData(Synthetic)]
    public async Task EveryDbfValue_IsInvariantText_InAnyCulture(string cultureName)
    {
        var archive = WriteArchive();

        IReadOnlyList<GeoFeature> features;
        using (CultureScope.Use(CultureOf(cultureName)))
            features = (await ImportAsync(archive)).GetAll();

        features.Should().ContainSingle();
        var feature = features[0];
        feature.Properties.Name.Should().Be("1234567.25", "a numeric name field is invariant text too");
        feature.Properties.CustomAttributes.Should().Equal(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["NAME"] = "1234567.25",
                ["HEIGHT"] = "11.5",
                ["LOAD"] = "-1234567.75",
                ["COUNT"] = "-42",
                ["BIG"] = "9876543210",
                ["INSTALLED"] = "2026-12-03",
                ["ACTIVE"] = "True",
                ["MATERIAL"] = "concreto",
            });
    }

    [Theory]
    [InlineData("pt-BR")]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    public async Task ABdgdPole_WithNumericColumns_ImportsInACommaDecimalCulture(string cultureName)
    {
        var header = new DbaseFileHeader();
        header.AddColumn("COD_ID", 'C', 50, 0);
        header.AddColumn("TIP_EST", 'C', 50, 0);
        header.AddColumn("ALT_TOT", 'N', 10, 2);
        header.AddColumn("CAP_TRC", 'N', 18, 2);
        var archive = WriteArchive(header, new AttributesTable(StringComparer.Ordinal)
        {
            { "COD_ID", "PN0001" }, { "TIP_EST", "Concreto DT" }, { "ALT_TOT", 11.5 }, { "CAP_TRC", 1250.5 },
        });
        var target = await ImportAsync(WriteArchive());
        target.Delete(target.GetAll().Single().Id);

        BdgdPonnotImportResult result;
        using (CultureScope.Use(CultureOf(cultureName)))
            result = await new BdgdPonnotImportService().ImportAsync(archive, target);

        result.Inserted.Should().Be(1, "ALT_TOT and CAP_TRC must reach the schema as numbers: {0}", string.Join("; ", result.Warnings));
        var pole = target.GetByAssetType(BdgdAssetTypeIds.Ponnot.ToString()).Single();
        pole.Properties.CustomAttributes["ALT_TOT"].Should().Be("11.5");
        pole.Properties.CustomAttributes["CAP_TRC"].Should().Be("1250.5");
    }

    [Theory]
    [InlineData("pt-BR")]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    [InlineData("de-CH")]
    [InlineData(Synthetic)]
    public void TheCultures_ReallyFormatDifferently(string cultureName)
    {
        var culture = CultureOf(cultureName);

        (-1234567.75).ToString("N2", culture).Should().NotBe("-1,234,567.75", "{0} must have other number separators than the invariant culture", cultureName);
        new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Unspecified).ToString(culture).Should().NotStartWith("2026-12-03");
    }

    private static CultureInfo CultureOf(string name)
    {
        if (!string.Equals(name, Synthetic, StringComparison.Ordinal))
            return new CultureInfo(name);

        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = "·";
        culture.NumberFormat.NumberGroupSeparator = "_";
        culture.NumberFormat.NegativeSign = "−";
        culture.DateTimeFormat.ShortDatePattern = "dd.MM.yyyy";
        return culture;
    }

    private static byte[] WriteArchive()
    {
        var attributes = new AttributesTable(StringComparer.Ordinal)
        {
            { "NAME", 1234567.25 },
            { "HEIGHT", 11.5 },
            { "LOAD", -1234567.75 },
            { "COUNT", -42 },
            { "BIG", 9876543210L },
            { "INSTALLED", new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Unspecified) },
            { "ACTIVE", true },
            { "MATERIAL", "concreto" },
        };

        var header = new DbaseFileHeader();
        header.AddColumn("NAME", 'N', 18, 2);
        header.AddColumn("HEIGHT", 'N', 10, 2);
        header.AddColumn("LOAD", 'N', 18, 2);
        header.AddColumn("COUNT", 'N', 9, 0);
        header.AddColumn("BIG", 'N', 18, 0);
        header.AddColumn("INSTALLED", 'D', 8, 0);
        header.AddColumn("ACTIVE", 'L', 1, 0);
        header.AddColumn("MATERIAL", 'C', 50, 0);
        return WriteArchive(header, attributes);
    }

    private static byte[] WriteArchive(DbaseFileHeader header, AttributesTable attributes)
    {
        using var invariant = CultureScope.Use(CultureInfo.InvariantCulture);
        header.NumRecords = 1;

        var tempDir = Path.Combine(Path.GetTempPath(), "shp_culture_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var basePath = Path.Combine(tempDir, "fixture");
            new ShapefileDataWriter(basePath, Factory) { Header = header }
                .Write([new Feature(Factory.CreatePoint(new Coordinate(-38.5, -12.9)), attributes)]);

            var zipPath = Path.Combine(tempDir, "archive.zip");
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                foreach (var file in Directory.GetFiles(tempDir, "fixture.*"))
                    zip.CreateEntryFromFile(file, Path.GetFileName(file));
            }

            return File.ReadAllBytes(zipPath);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static Task<IAssetProvider> ImportAsync(byte[] archive)
    {
        var config = new ProviderConfig();
        config.Set("name", "fixture");
        config.Set("archive_content", Convert.ToBase64String(archive));

        return new ShapefileProviderPlugin().CreateAsync(config, null!);
    }
}
