namespace GeoAssets.Tools.GlyphBuilder;

/// <summary>
/// The command line of the glyph builder (XD01-505): <c>build</c> renders every range of a font into
/// <c>{out}/{stack}/{range}.pbf</c> and copies the font's license next to them; <c>verify</c> decodes one range file back.
/// Paths default to the repository's (found by walking up to <c>GeoAssets.sln</c>).
/// </summary>
internal sealed record GlyphBuilderOptions(string Command, string FontPath, string LicensePath, string OutputDirectory, string FontStack, string? VerifyPath)
{
    /// <summary>The font stack name the map's symbol layers ask for (<c>text-font</c>) — also the directory name.</summary>
    public const string DefaultFontStack = "DejaVuSans-Regular";

    /// <summary>The usage text.</summary>
    public const string Usage = """
        GeoAssets.Tools.GlyphBuilder — MapLibre PBF glyph ranges from a TrueType font (XD01-505)

          build  [--font <ttf>] [--license <txt>] [--out <dir>] [--stack <name>]
                 Writes <out>/<stack>/<start>-<end>.pbf for all 256 ranges (0-255 … 65280-65535; a range the font has
                 no glyph in holds just its stack) and copies the license next to them.
                 Defaults: the repository's DejaVu Sans, apps/GeoAssets.Shared/wwwroot/glyphs, DejaVuSans-Regular.
          verify <file.pbf> [--char <code point>]
                 Decodes a range file and prints its stack, range, glyph count and one glyph (default 65, 'A').
        """;

    /// <summary>Reads <paramref name="args"/>; <c>null</c> options and the reason when they are not valid.</summary>
    public static (GlyphBuilderOptions? Options, string? Error) Parse(IReadOnlyList<string> args, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Count == 0) return (null, "No command.");

        var command = args[0];
        var fontDirectory = Path.Combine(repositoryRoot, "verticals", "NeutralOperator", "GeoAssets.NeutralOperator.Domain", "Evidence", "Fonts");
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        string? positional = null;
        for (var i = 1; i < args.Count; i++)
        {
            if (args[i].StartsWith("--", StringComparison.Ordinal))
            {
                if (i + 1 >= args.Count) return (null, $"{args[i]} needs a value.");
                values[args[i]] = args[++i];
            }
            else
            {
                positional ??= args[i];
            }
        }

        if (command is not ("build" or "verify")) return (null, $"Unknown command '{command}'.");
        if (string.Equals(command, "verify", StringComparison.Ordinal) && positional is null) return (null, "verify needs a .pbf file.");

        return (new GlyphBuilderOptions(
            command,
            values.GetValueOrDefault("--font") ?? Path.Combine(fontDirectory, "DejaVuSans.ttf"),
            values.GetValueOrDefault("--license") ?? Path.Combine(fontDirectory, "LICENSE-DejaVu.txt"),
            values.GetValueOrDefault("--out") ?? Path.Combine(repositoryRoot, "apps", "GeoAssets.Shared", "wwwroot", "glyphs"),
            values.GetValueOrDefault("--stack") ?? DefaultFontStack,
            positional)
        {
            VerifyCodePoint = values.TryGetValue("--char", out var c) && int.TryParse(c, System.Globalization.CultureInfo.InvariantCulture, out var cp) ? cp : 'A',
        }, null);
    }

    /// <summary>The glyph <c>verify</c> prints.</summary>
    public int VerifyCodePoint { get; init; } = 'A';

    /// <summary>The nearest directory at or above <paramref name="start"/> holding <c>GeoAssets.sln</c>; <paramref name="start"/> when none does.</summary>
    public static string FindRepositoryRoot(string start)
    {
        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "GeoAssets.sln"))) return directory.FullName;
        }

        return start;
    }
}
