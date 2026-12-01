namespace GeoAssets.Tools.GlyphBuilder;

/// <summary>
/// Developer tool (XD01-505): renders MapLibre's PBF glyph ranges from a font, for the map's self-hosted label glyphs.
/// See <see cref="GlyphBuilderOptions.Usage"/> and this folder's README.
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var root = GlyphBuilderOptions.FindRepositoryRoot(Directory.GetCurrentDirectory());
        var (options, error) = GlyphBuilderOptions.Parse(args, root);
        if (options is null)
        {
            await Console.Error.WriteLineAsync(error);
            await Console.Error.WriteLineAsync(GlyphBuilderOptions.Usage);
            return 2;
        }

        return string.Equals(options.Command, "build", StringComparison.Ordinal)
            ? await GlyphBuilderCommands.BuildAsync(options, Console.Out, CancellationToken.None)
            : await GlyphBuilderCommands.VerifyAsync(options, Console.Out, CancellationToken.None);
    }
}
