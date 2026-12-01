using FluentAssertions;
using GeoAssets.Tools.GlyphBuilder.Tests.Support;
using Xunit;

namespace GeoAssets.Tools.GlyphBuilder.Tests;

/// <summary>XD01-505 — <see cref="GlyphBuilderCommands.VerifyAsync"/>: a range file decoded back and one glyph printed.</summary>
public sealed class GlyphBuilderVerifyTests
{
    private static GlyphBuilderOptions Verify(string path, int codePoint = 'A') =>
        new("verify", RepositoryPaths.Font, RepositoryPaths.License, "out", GlyphBuilderOptions.DefaultFontStack, path) { VerifyCodePoint = codePoint };

    private static async Task<(int ExitCode, string Output)> RunAsync(GlyphBuilderOptions options)
    {
        using var output = new StringWriter();
        var exitCode = await GlyphBuilderCommands.VerifyAsync(options, output, CancellationToken.None);
        return (exitCode, output.ToString());
    }

    [Fact]
    public async Task Verify_TheCommittedLatinRange_IsSound_AndPrintsA()
    {
        var (exitCode, output) = await RunAsync(Verify(RepositoryPaths.CommittedRange("0-255")));

        exitCode.Should().Be(0);
        output.Should().StartWith("stack 'DejaVuSans-Regular', range 0-255, ").And.Contain(" 0 with a bitmap of the wrong size.");
        output.Should().Contain("glyph 65: width ").And.Contain("#").And.Contain(".");
    }

    [Fact]
    public async Task Verify_AGlyphWithoutABitmap_PrintsItsMetricsOnly()
    {
        var (exitCode, output) = await RunAsync(Verify(RepositoryPaths.CommittedRange("0-255"), ' '));

        exitCode.Should().Be(0);
        output.Should().Contain("glyph 32: width 0, height 0, left 0, ");
        output.Should().NotContain("#");
    }

    [Fact]
    public async Task Verify_ACharNotInTheRange_SaysSo()
    {
        var (exitCode, output) = await RunAsync(Verify(RepositoryPaths.CommittedRange("0-255"), 0x4E00));

        exitCode.Should().Be(0);
        output.Should().Contain("glyph 19968: not in the range.");
    }

    [Fact]
    public async Task Verify_ABitmapOfTheWrongSize_ExitsOne()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "bad.pbf");
        var bad = new GlyphRange("S", "0-255", [new GlyphRecord('A', new byte[10], 2, 2, 0, -5, 8), new GlyphRecord(32, null, 0, 0, 0, -23, 8)]);
        await File.WriteAllBytesAsync(path, bad.Encode());

        var (exitCode, output) = await RunAsync(Verify(path));

        exitCode.Should().Be(1);
        output.Should().Contain(", 2 glyphs, 1 with a bitmap of the wrong size.");
    }

    [Fact]
    public async Task Verify_AFileThatIsNotARange_Throws()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "not.pbf");
        await File.WriteAllBytesAsync(path, new ProtobufWriter().UInt32(1, 3).ToArray());

        await FluentActions.Awaiting(() => RunAsync(Verify(path))).Should().ThrowAsync<InvalidDataException>();
    }

    [Fact]
    public async Task Verify_NullOptionsOrOutput_Throw()
    {
        await FluentActions.Awaiting(() => GlyphBuilderCommands.VerifyAsync(null!, TextWriter.Null, CancellationToken.None))
            .Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => GlyphBuilderCommands.VerifyAsync(Verify("x.pbf"), null!, CancellationToken.None))
            .Should().ThrowAsync<ArgumentNullException>();
    }
}
