namespace GeoAssets.Tools.GlyphBuilder.Tests.Support;

/// <summary>
/// The two <c>build</c> runs (about 10 s each) every build test reads, made once per test run into a temporary folder
/// that is deleted when the process exits.
/// </summary>
internal static class BuiltGlyphs
{
    private static readonly Lazy<Task<BuiltGlyphRuns>> Lazy = new(() => Task.Run(BuildTwiceAsync), LazyThreadSafetyMode.ExecutionAndPublication);

    public static Task<BuiltGlyphRuns> RunsAsync() => Lazy.Value;

    private static async Task<BuiltGlyphRuns> BuildTwiceAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "glyph-builder-tests-" + Guid.NewGuid().ToString("N"));
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        };

        var first = Path.Combine(root, "first");
        var second = Path.Combine(root, "second");
        using var output = new StringWriter();
        var exitCode = await GlyphBuilderCommands.BuildAsync(Options(first), output, CancellationToken.None);
        await GlyphBuilderCommands.BuildAsync(Options(second), TextWriter.Null, CancellationToken.None);
        return new BuiltGlyphRuns(
            Path.Combine(first, GlyphBuilderOptions.DefaultFontStack),
            Path.Combine(second, GlyphBuilderOptions.DefaultFontStack),
            exitCode,
            output.ToString());
    }

    private static GlyphBuilderOptions Options(string outputDirectory) =>
        new("build", RepositoryPaths.Font, RepositoryPaths.License, outputDirectory, GlyphBuilderOptions.DefaultFontStack, null);
}
