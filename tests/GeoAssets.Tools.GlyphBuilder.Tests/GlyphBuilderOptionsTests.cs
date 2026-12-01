using FluentAssertions;
using GeoAssets.Tools.GlyphBuilder.Tests.Support;
using Xunit;

namespace GeoAssets.Tools.GlyphBuilder.Tests;

/// <summary>XD01-505 — <see cref="GlyphBuilderOptions"/>: the build/verify command line.</summary>
public sealed class GlyphBuilderOptionsTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "repo");

    private static string Under(params string[] parts) => Path.Combine([Root, .. parts]);

    [Fact]
    public void Parse_NullArgs_Throws() =>
        FluentActions.Invoking(() => GlyphBuilderOptions.Parse(null!, Root)).Should().Throw<ArgumentNullException>();

    [Fact]
    public void Parse_NoArgs_IsNoCommand()
    {
        var (options, error) = GlyphBuilderOptions.Parse([], Root);

        options.Should().BeNull();
        error.Should().Be("No command.");
    }

    [Fact]
    public void Parse_AnUnknownCommand_IsAnError()
    {
        var (options, error) = GlyphBuilderOptions.Parse(["render"], Root);

        options.Should().BeNull();
        error.Should().Be("Unknown command 'render'.");
    }

    [Fact]
    public void Parse_Build_DefaultsToTheRepositorysFontLicenseGlyphsAndStack()
    {
        var (options, error) = GlyphBuilderOptions.Parse(["build"], Root);

        error.Should().BeNull();
        options.Should().Be(new GlyphBuilderOptions(
            "build",
            Under("verticals", "NeutralOperator", "GeoAssets.NeutralOperator.Domain", "Evidence", "Fonts", "DejaVuSans.ttf"),
            Under("verticals", "NeutralOperator", "GeoAssets.NeutralOperator.Domain", "Evidence", "Fonts", "LICENSE-DejaVu.txt"),
            Under("apps", "GeoAssets.Shared", "wwwroot", "glyphs"),
            "DejaVuSans-Regular",
            null));
        options!.VerifyCodePoint.Should().Be('A');
    }

    [Fact]
    public void Parse_Build_TakesEveryOverride()
    {
        var (options, _) = GlyphBuilderOptions.Parse(["build", "--font", "f.ttf", "--license", "l.txt", "--out", "o", "--stack", "Noto-Regular"], Root);

        options!.FontPath.Should().Be("f.ttf");
        options.LicensePath.Should().Be("l.txt");
        options.OutputDirectory.Should().Be("o");
        options.FontStack.Should().Be("Noto-Regular");
    }

    [Fact]
    public void Parse_AnOptionWithoutAValue_IsAnError()
    {
        var (options, error) = GlyphBuilderOptions.Parse(["build", "--out"], Root);

        options.Should().BeNull();
        error.Should().Be("--out needs a value.");
    }

    [Fact]
    public void Parse_AnOptionGivenTwice_TakesTheLast() =>
        GlyphBuilderOptions.Parse(["build", "--stack", "a", "--stack", "b"], Root).Options!.FontStack.Should().Be("b");

    [Fact]
    public void Parse_VerifyWithoutAFile_IsAnError()
    {
        var (options, error) = GlyphBuilderOptions.Parse(["verify", "--char", "66"], Root);

        options.Should().BeNull();
        error.Should().Be("verify needs a .pbf file.");
    }

    [Fact]
    public void Parse_Verify_TakesTheFirstPositionalFile_AndTheChar()
    {
        var (options, error) = GlyphBuilderOptions.Parse(["verify", "a.pbf", "b.pbf", "--char", "103"], Root);

        error.Should().BeNull();
        options!.Command.Should().Be("verify");
        options.VerifyPath.Should().Be("a.pbf");
        options.VerifyCodePoint.Should().Be('g');
    }

    [Theory]
    [InlineData("x")]
    [InlineData("")]
    [InlineData("6.5")]
    public void Parse_AnUnreadableChar_IsA(string value) =>
        GlyphBuilderOptions.Parse(["verify", "a.pbf", "--char", value], Root).Options!.VerifyCodePoint.Should().Be('A');

    [Fact]
    public void Parse_CommandsAreCaseSensitive() =>
        GlyphBuilderOptions.Parse(["Build"], Root).Error.Should().Be("Unknown command 'Build'.");

    [Fact]
    public void Usage_NamesBothCommands() =>
        GlyphBuilderOptions.Usage.Should().Contain("build").And.Contain("verify <file.pbf>").And.Contain("DejaVuSans-Regular");

    [Fact]
    public void FindRepositoryRoot_FromBelowIt_IsTheFolderWithTheSolution()
    {
        var nested = Path.Combine(RepositoryPaths.Root, "apps", "GeoAssets.Shared", "wwwroot");

        GlyphBuilderOptions.FindRepositoryRoot(nested).Should().Be(RepositoryPaths.Root);
        File.Exists(Path.Combine(RepositoryPaths.Root, "GeoAssets.sln")).Should().BeTrue();
    }

    [Fact]
    public void FindRepositoryRoot_OutsideAnyRepository_IsTheStart()
    {
        using var temp = new TempDirectory();

        GlyphBuilderOptions.FindRepositoryRoot(temp.Path).Should().Be(temp.Path);
    }
}
