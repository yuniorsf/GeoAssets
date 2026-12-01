namespace GeoAssets.Tools.GlyphBuilder.Tests.Support;

/// <summary>The repository files the glyph builder reads and writes (XD01-505), found from the test assembly's folder.</summary>
internal static class RepositoryPaths
{
    public static string Root { get; } = GlyphBuilderOptions.FindRepositoryRoot(AppContext.BaseDirectory);

    public static string FontDirectory { get; } =
        Path.Combine(Root, "verticals", "NeutralOperator", "GeoAssets.NeutralOperator.Domain", "Evidence", "Fonts");

    public static string Font { get; } = Path.Combine(FontDirectory, "DejaVuSans.ttf");

    public static string License { get; } = Path.Combine(FontDirectory, "LICENSE-DejaVu.txt");

    public static string GlyphsDirectory { get; } = Path.Combine(Root, "apps", "GeoAssets.Shared", "wwwroot", "glyphs");

    public static string CommittedStack { get; } = Path.Combine(GlyphsDirectory, GlyphBuilderOptions.DefaultFontStack);

    public static string CommittedRange(string name) => Path.Combine(CommittedStack, name + ".pbf");
}
