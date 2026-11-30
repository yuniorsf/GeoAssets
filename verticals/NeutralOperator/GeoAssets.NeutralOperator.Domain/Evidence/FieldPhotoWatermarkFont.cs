using System.Security.Cryptography;

namespace GeoAssets.NeutralOperator.Domain.Evidence;

/// <summary>
/// The font <see cref="FieldPhotoWatermarker"/> draws its text with (XD01-490): DejaVu Sans 2.35, embedded in this
/// assembly (license: <c>Evidence/Fonts/LICENSE-DejaVu.txt</c>), so the watermark never depends on the host's fonts —
/// ImageMagick finds none on a Linux host without fontconfig fonts (CI, the server containers) and throws
/// <c>UnableToReadFont</c>. Magick.NET reads a font from a file only, so the embedded copy is written once per process
/// to the temp directory under a name carrying its content hash (a changed font never reuses an old file), atomically
/// (written beside it, then moved into place, so no reader ever sees a partial file).
/// </summary>
public static class FieldPhotoWatermarkFont
{
    /// <summary>The manifest name of the embedded font.</summary>
    public const string ResourceName = "GeoAssets.NeutralOperator.Domain.Evidence.Fonts.DejaVuSans.ttf";

    private static readonly Lazy<string> Extracted = new(Extract, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>The path of the font file, written on first use.</summary>
    /// <exception cref="InvalidOperationException">The font is not embedded, or it can't be written to the temp directory.</exception>
    public static string FilePath => Extracted.Value;

    /// <summary>The embedded font's bytes.</summary>
    /// <exception cref="InvalidOperationException">The font is not embedded.</exception>
    public static byte[] ReadEmbedded()
    {
        using var stream = typeof(FieldPhotoWatermarkFont).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The watermark font '{ResourceName}' is not embedded in {typeof(FieldPhotoWatermarkFont).Assembly.GetName().Name}.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static string Extract()
    {
        var bytes = ReadEmbedded();
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes))[..16];
        var directory = Path.Combine(Path.GetTempPath(), "geoassets-fonts");
        var path = Path.Combine(directory, $"DejaVuSans-{hash}.ttf");
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length == bytes.Length) return path;

            Directory.CreateDirectory(directory);
            var staging = Path.Combine(directory, $"DejaVuSans-{hash}.{Guid.NewGuid():N}.tmp");
            File.WriteAllBytes(staging, bytes);
            try
            {
                File.Move(staging, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(staging)) File.Delete(staging);
            }
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"The watermark font could not be written to '{path}'.", ex);
        }
    }
}
