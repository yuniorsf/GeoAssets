using System.Diagnostics;
using System.Globalization;
using System.Text;
using FluentAssertions;
using GeoAssets.Core.MarkerOutlines;
using Xunit;

namespace GeoAssets.Core.Tests.MarkerOutlines;

/// <summary>
/// XD01-511 — a pasted SVG document (<see cref="SvgPathOutline.ParseSvg"/>, <see cref="SvgPathOutline.ExtractPathData"/>):
/// only its <c>&lt;path d&gt;</c> values are read, in document order and any namespace; a document that isn't SVG, or has
/// no path, is refused; a DTD is ignored and nothing external — file, URL, entity — is ever resolved (an external entity
/// is never read, an entity expansion bomb stays bounded); scripts, event handlers and other markup never reach the
/// outline; and more than <see cref="MarkerOutlineLimits.MaxSvgTextLength"/> characters is refused unread.
/// </summary>
public sealed class SvgPathOutlineSvgTests : IDisposable
{
    private const string Svg = "http://www.w3.org/2000/svg";
    private const string UnitSquare = "M -1 -1 L 1 -1 L 1 1 L -1 1 Z";
    private readonly string _secretFile = Path.Combine(Path.GetTempPath(), $"xd01-511-{Guid.NewGuid():N}.txt");

    public SvgPathOutlineSvgTests() => File.WriteAllText(_secretFile, "M 0 0 L 10 0 L 10 10 L 0 10 Z");

    public void Dispose() => File.Delete(_secretFile);

    // ── ExtractPathData ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void ExtractPathData_JoinsEveryPathsD_InDocumentOrder_Trimmed()
    {
        var svg = $"""
            <svg xmlns="{Svg}" viewBox="0 0 24 24">
              <g transform="translate(5 5)"><path d="  M0 0 H10 V10 H0 Z  " fill="red"/></g>
              <path d='M3 3 H7 V7 H3 Z'/>
              <circle cx="1" cy="1" r="1"/>
            </svg>
            """;

        SvgPathOutline.ExtractPathData(svg).Should().Be("M0 0 H10 V10 H0 Z M3 3 H7 V7 H3 Z");
    }

    [Fact]
    public void ExtractPathData_SkipsPathsWithoutOrWithABlankD()
    {
        var svg = $"""<svg xmlns="{Svg}"><path/><path d=""/><path d="   "/><path d="M0 0 H1 V1 Z"/></svg>""";

        SvgPathOutline.ExtractPathData(svg).Should().Be("M0 0 H1 V1 Z");
    }

    [Theory]
    [InlineData("<svg/>")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><rect width=\"10\" height=\"10\"/><polygon points=\"0,0 1,0 1,1\"/></svg>")]
    [InlineData("<svg><g><title>path</title><desc>d=\"M0 0 H1 V1 Z\"</desc></g></svg>")]
    public void ExtractPathData_NoPath_IsEmpty(string svg) =>
        SvgPathOutline.ExtractPathData(svg).Should().BeEmpty();

    [Theory]
    [InlineData("<svg:svg xmlns:svg=\"http://www.w3.org/2000/svg\"><svg:path d=\"M0 0 H1 V1 Z\"/></svg:svg>")]
    [InlineData("<svg xmlns=\"urn:anything\"><path d=\"M0 0 H1 V1 Z\"/></svg>")]
    [InlineData("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!-- an editor's comment -->\n<svg><path d=\"M0 0 H1 V1 Z\"/></svg>")]
    [InlineData("<svg><path d=\"&#77;0 0 H1 V1 Z\"/></svg>")]
    public void ExtractPathData_AnyNamespaceOrProlog_ReadsThePath(string svg) =>
        SvgPathOutline.ExtractPathData(svg).Should().Be("M0 0 H1 V1 Z");

    [Theory]
    [InlineData("")]
    [InlineData("M 0 0 L 10 0 L 10 10 Z")]
    [InlineData("<html><body><svg><path d=\"M0 0 H1 V1 Z\"/></svg></body></html>")]
    [InlineData("<SVG><path d=\"M0 0 H1 V1 Z\"/></SVG>")]
    [InlineData("<svg><path d=\"M0 0 H1 V1 Z\"></svg>")]
    [InlineData("<svg><path d=\"M0 0 H1 V1 Z\"/></svg><svg/>")]
    [InlineData("<svg><path d=\"M0 0 H1 V1 Z\"/>")]
    [InlineData("{\"d\":\"M0 0 H1 V1 Z\"}")]
    public void ExtractPathData_NotWellFormedSvg_IsNull(string text) =>
        SvgPathOutline.ExtractPathData(text).Should().BeNull();

    [Fact]
    public void ExtractPathData_Null_Throws() =>
        FluentActions.Invoking(() => SvgPathOutline.ExtractPathData(null!)).Should().Throw<ArgumentNullException>();

    // ── Nothing external, nothing run ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void ExtractPathData_AnExternalDtd_IsIgnoredAndNeverRead()
    {
        // The DTD names a file that doesn't exist: resolving it would throw; ignoring it reads the path.
        var svg = $"""<!DOCTYPE svg SYSTEM "file:///nonexistent/{Guid.NewGuid():N}.dtd"><svg><path d="M0 0 H1 V1 Z"/></svg>""";

        SvgPathOutline.ExtractPathData(svg).Should().Be("M0 0 H1 V1 Z");
    }

    [Fact]
    public void ParseSvg_AnExternalEntity_IsNeverRead()
    {
        // The entity names a local file holding valid path data: had it been read, this would be a valid square.
        var uri = new Uri(_secretFile).AbsoluteUri;
        var svg = $"""
            <!DOCTYPE svg [<!ENTITY xxe SYSTEM "{uri}">]>
            <svg xmlns="{Svg}"><path d="&xxe;"/></svg>
            """;

        var result = SvgPathOutline.ParseSvg(svg);

        result.IsValid.Should().BeFalse("the file's content must never reach the outline");
        result.Error.Should().Be(MarkerOutlineError.NotSvg);
        SvgPathOutline.ExtractPathData(svg).Should().BeNull();
    }

    [Fact]
    public void ParseSvg_AnExternalEntityInText_IsNeverRead()
    {
        var uri = new Uri(_secretFile).AbsoluteUri;
        var svg = $"""<!DOCTYPE svg [<!ENTITY xxe SYSTEM "{uri}">]><svg><text>&xxe;</text><path d="M0 0 H1 V1 Z"/></svg>""";

        var data = SvgPathOutline.ExtractPathData(svg);

        (data ?? string.Empty).Should().NotContain("10 10");
    }

    [Fact]
    public void ParseSvg_AnEntityExpansionBomb_IsRefusedQuickly()
    {
        var dtd = new StringBuilder("<!DOCTYPE svg [<!ENTITY lol0 \"M0 0 L1 0 L1 1 Z \">");
        for (var i = 1; i <= 9; i++)
            dtd.Append(CultureInfo.InvariantCulture, $"<!ENTITY lol{i} \"{string.Concat(Enumerable.Repeat($"&lol{i - 1};", 10))}\">");
        dtd.Append("]>");
        var svg = dtd + $"""<svg xmlns="{Svg}"><path d="&lol9;"/></svg>""";
        var watch = Stopwatch.StartNew();

        var result = SvgPathOutline.ParseSvg(svg);

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void ParseSvg_ScriptsAndEventHandlers_NeverReachTheOutline()
    {
        var svg = $"""
            <svg xmlns="{Svg}" onload="alert(1)">
              <script type="text/javascript"><![CDATA[ document.body.innerHTML = '<path d="M0 0 H99 V99 Z"/>'; ]]></script>
              <script>alert('x')</script>
              <foreignObject><body xmlns="http://www.w3.org/1999/xhtml"><img src="x" onerror="alert(2)"/></body></foreignObject>
              <path d="M0 0 H10 V10 H0 Z" onclick="alert(3)" style="fill:url(javascript:alert(4))"/>
            </svg>
            """;

        var result = SvgPathOutline.ParseSvg(svg);

        result.IsValid.Should().BeTrue($"{result.Error}");
        result.Outline.Should().Be(UnitSquare);
        result.Outline.Should().MatchRegex(@"^[MLZ0-9 .\-]+$");
        SvgPathOutline.ExtractPathData(svg).Should().Be("M0 0 H10 V10 H0 Z");
    }

    [Fact]
    public void ParseSvg_ScriptInsideTheD_IsASyntaxError_NothingKept()
    {
        var svg = """<svg><path d="M0 0 H10 V10 Z &lt;script&gt;alert(1)&lt;/script&gt;"/></svg>""";

        var result = SvgPathOutline.ParseSvg(svg);

        result.Error.Should().Be(MarkerOutlineError.Syntax);
        result.Outline.Should().BeNull();
    }

    // ── ParseSvg ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void ParseSvg_SeveralPaths_AreOneOutline_HolesKept()
    {
        var svg = $"""<svg xmlns="{Svg}"><path d="M0 0 H10 V10 H0 Z"/><path d="M3 3 H7 V7 H3 Z"/></svg>""";

        var result = SvgPathOutline.ParseSvg(svg);

        result.Rings.Should().Be(2);
        result.Outline.Should().Be(SvgPathOutline.Parse("M0 0 H10 V10 H0 Z M3 3 H7 V7 H3 Z").Outline);
    }

    [Fact]
    public void ParseSvg_ASecondPathStartingRelative_IsRelativeToTheFirstsEnd_AsOnePathData()
    {
        // Joined, "m" after "Z" is relative to the closed sub-path's start (0, 0).
        var svg = """<svg><path d="M0 0 H10 V10 H0 Z"/><path d="m20 0 h10 v10 h-10 z"/></svg>""";

        SvgPathOutline.ParseSvg(svg).Outline.Should().Be(SvgPathOutline.Parse("M0 0 H10 V10 H0 Z M20 0 H30 V10 H20 Z").Outline);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \n ")]
    public void ParseSvg_NoText_IsEmpty(string? svg) =>
        SvgPathOutline.ParseSvg(svg).Error.Should().Be(MarkerOutlineError.Empty);

    [Theory]
    [InlineData("M 0 0 L 10 0 L 10 10 Z")]
    [InlineData("<html/>")]
    [InlineData("<svg>")]
    public void ParseSvg_NotSvg_IsNotSvg(string text) =>
        SvgPathOutline.ParseSvg(text).Error.Should().Be(MarkerOutlineError.NotSvg);

    [Fact]
    public void ParseSvg_NoPath_IsNoPath() =>
        SvgPathOutline.ParseSvg($"""<svg xmlns="{Svg}"><rect width="1" height="1"/></svg>""").Error.Should().Be(MarkerOutlineError.NoPath);

    [Fact]
    public void ParseSvg_APathsBadData_IsItsSyntaxError() =>
        SvgPathOutline.ParseSvg("""<svg><path d="L 0 0"/></svg>""").Error.Should().Be(MarkerOutlineError.Syntax);

    [Fact]
    public void ParseSvg_ExactlyTheMaximumLength_IsRead()
    {
        var svg = $"""<svg xmlns="{Svg}"><path d="M0 0 H10 V10 H0 Z"/></svg>""";
        svg = svg.PadRight(MarkerOutlineLimits.MaxSvgTextLength);
        svg.Length.Should().Be(262144);

        SvgPathOutline.ParseSvg(svg).Outline.Should().Be(UnitSquare);
    }

    [Fact]
    public void ParseSvg_OneCharacterTooLong_IsRefusedUnread()
    {
        var svg = $"""<svg xmlns="{Svg}"><path d="M0 0 H10 V10 H0 Z"/></svg>""".PadRight(MarkerOutlineLimits.MaxSvgTextLength + 1);

        var result = SvgPathOutline.ParseSvg(svg);

        result.Error.Should().Be(MarkerOutlineError.TooLong);
        result.Message.Should().Contain("262144");
    }

    [Fact]
    public void ParseSvg_PathDataLongerThanItsOwnLimit_IsTooLong()
    {
        // Within the SVG limit, but its paths' data exceeds the path data's.
        var d = "M 0 0" + new string(' ', MarkerOutlineLimits.MaxTextLength) + "L 10 0 L 10 10 Z";
        var svg = $"""<svg><path d="{d}"/></svg>""";

        SvgPathOutline.ParseSvg(svg).Error.Should().Be(MarkerOutlineError.TooLong);
    }
}
