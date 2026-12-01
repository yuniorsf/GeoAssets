using FluentAssertions;
using GeoAssets.Tools.GlyphBuilder.Tests.Support;
using Xunit;

namespace GeoAssets.Tools.GlyphBuilder.Tests;

/// <summary>
/// XD01-505 — <see cref="GlyphBuilderCommands.BuildAsync"/>: every range of the font and its license, the same bytes on
/// every run, and the same glyphs as the committed <c>apps/GeoAssets.Shared/wwwroot/glyphs/</c>.
/// </summary>
public sealed class GlyphBuilderBuildTests
{
    private static IEnumerable<string> RangeNames() =>
        Enumerable.Range(0, GlyphConventions.RangeCount).Select(i => GlyphConventions.RangeName(i * GlyphConventions.RangeSize));

    [Fact]
    public async Task Build_ExitsZero_AndWritesAllRangesAndTheLicense()
    {
        var built = await BuiltGlyphs.RunsAsync();
        built.FirstExitCode.Should().Be(0);
        Directory.GetFiles(built.FirstStack, "*.pbf").Select(Path.GetFileNameWithoutExtension).Should().BeEquivalentTo(RangeNames());
        (await File.ReadAllBytesAsync(Path.Combine(built.FirstStack, "LICENSE-DejaVu.txt"))).Should().Equal(await File.ReadAllBytesAsync(RepositoryPaths.License));
    }

    [Fact]
    public async Task Build_ReportsEachNonEmptyRange_ThenTheTotals()
    {
        var built = await BuiltGlyphs.RunsAsync();
        var lines = built.FirstOutput.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        lines[0].Should().StartWith("0-255.pbf");
        lines[^1].Should().StartWith("DejaVu Sans → ").And.Contain(": 256 ranges, ");
    }

    [Fact]
    public async Task Build_TwoRuns_AreByteIdentical()
    {
        var built = await BuiltGlyphs.RunsAsync();
        foreach (var name in RangeNames())
        {
            (await File.ReadAllBytesAsync(Path.Combine(built.SecondStack, name + ".pbf")))
                .Should().Equal(await File.ReadAllBytesAsync(Path.Combine(built.FirstStack, name + ".pbf")), "range {0}", name);
        }
    }

    [Theory]
    [InlineData("0-255")]
    [InlineData("256-511")]
    [InlineData("768-1023")]
    [InlineData("1024-1279")]
    [InlineData("8192-8447")]
    public async Task Build_MatchesTheCommittedRange_GlyphByGlyph(string name)
    {
        var built = await BuiltGlyphs.RunsAsync();
        var fresh = GlyphRange.Decode(await File.ReadAllBytesAsync(Path.Combine(built.FirstStack, name + ".pbf")));
        var committed = GlyphRange.Decode(await File.ReadAllBytesAsync(RepositoryPaths.CommittedRange(name)));

        fresh.FontStack.Should().Be(committed.FontStack);
        fresh.Range.Should().Be(committed.Range);
        fresh.Glyphs.Select(g => g.Id).Should().Equal(committed.Glyphs.Select(g => g.Id));
        fresh.Glyphs.Select(g => g.Advance).Should().Equal(committed.Glyphs.Select(g => g.Advance));
        if (OperatingSystem.IsMacOS())
        {
            // The committed glyphs were rendered on macOS; another platform's font scaler may move an outline by a
            // fraction of a pixel, so only there are the metrics and distance fields compared exactly.
            fresh.Glyphs.Select(Metrics).Should().Equal(committed.Glyphs.Select(Metrics));
            for (var i = 0; i < fresh.Glyphs.Count; i++)
                fresh.Glyphs[i].Bitmap.Should().Equal(committed.Glyphs[i].Bitmap, "glyph {0}", fresh.Glyphs[i].Id);
        }
        else
        {
            for (var i = 0; i < fresh.Glyphs.Count; i++)
                Math.Abs(fresh.Glyphs[i].Width - committed.Glyphs[i].Width).Should().BeLessThanOrEqualTo(1, "glyph {0}", fresh.Glyphs[i].Id);
        }
    }

    [Fact]
    public async Task Build_OnMacOS_ReproducesTheCommittedFilesByteForByte()
    {
        if (!OperatingSystem.IsMacOS()) return;

        var built = await BuiltGlyphs.RunsAsync();

        foreach (var name in RangeNames())
        {
            (await File.ReadAllBytesAsync(Path.Combine(built.FirstStack, name + ".pbf")))
                .Should().Equal(await File.ReadAllBytesAsync(RepositoryPaths.CommittedRange(name)), "range {0}", name);
        }
    }

    [Fact]
    public async Task Build_NullOptionsOrOutput_Throw()
    {
        await FluentActions.Awaiting(() => GlyphBuilderCommands.BuildAsync(null!, TextWriter.Null, CancellationToken.None))
            .Should().ThrowAsync<ArgumentNullException>();
        var options = new GlyphBuilderOptions("build", RepositoryPaths.Font, RepositoryPaths.License, "x", "S", null);
        await FluentActions.Awaiting(() => GlyphBuilderCommands.BuildAsync(options, null!, CancellationToken.None))
            .Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task Build_Cancelled_Throws()
    {
        using var temp = new TempDirectory();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var options = new GlyphBuilderOptions("build", RepositoryPaths.Font, RepositoryPaths.License, temp.Path, "S", null);

        await FluentActions.Awaiting(() => GlyphBuilderCommands.BuildAsync(options, TextWriter.Null, cancelled.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    private static (int Id, int Width, int Height, int Left, int Top, int Advance) Metrics(GlyphRecord g) =>
        (g.Id, g.Width, g.Height, g.Left, g.Top, g.Advance);
}
