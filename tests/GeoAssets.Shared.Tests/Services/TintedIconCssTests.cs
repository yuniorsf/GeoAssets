using FluentAssertions;
using GeoAssets.Shared.Services;
using Xunit;

namespace GeoAssets.Shared.Tests.Services;

/// <summary>
/// XD01-510 — <see cref="TintedIconCss.Style"/>: the inline CSS of a tinted icon outside the map — <c>background-color</c> a
/// <c>#rgb</c>/<c>#rgba</c>/<c>#rrggbb</c>/<c>#rrggbbaa</c> hex color (anything else <c>currentColor</c>, so no color text
/// can add a declaration), and the icon as <c>-webkit-mask-image</c> and <c>mask-image</c> in a quoted <c>url("…")</c> no URL
/// can leave (its quotes, backslashes and line breaks percent-encoded).
/// </summary>
public sealed class TintedIconCssTests
{
    private static readonly Uri Pole = new("https://gw.example/icons/pole.svg");

    [Fact]
    public void Style_IsTheFillThenBothMasks_ExactlyThis() =>
        TintedIconCss.Style(Pole, "#ff8800").Should().Be(
            "background-color:#ff8800;"
            + "-webkit-mask-image:url(\"https://gw.example/icons/pole.svg\");"
            + "mask-image:url(\"https://gw.example/icons/pole.svg\")");

    [Theory]
    [InlineData("#fff")]
    [InlineData("#FFF")]
    [InlineData("#0f08")]
    [InlineData("#a0522d")]
    [InlineData("#A0522D")]
    [InlineData("#a0522d80")]
    public void Style_AHexColor_IsTheFill(string color) =>
        TintedIconCss.Style(Pole, color).Should().StartWith($"background-color:{color};");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("red")]
    [InlineData("transparent")]
    [InlineData("rgb(1, 2, 3)")]
    [InlineData("#")]
    [InlineData("#ff")]
    [InlineData("#fffff")]
    [InlineData("#fffffff")]
    [InlineData("#fffffffff")]
    [InlineData("#ggg")]
    [InlineData("#12345z")]
    [InlineData("ff8800")]
    [InlineData(" #ff8800")]
    [InlineData("#ff8800 ")]
    [InlineData("#f0f;")]
    [InlineData("#fff\"")]
    [InlineData("#f;x:y")]
    [InlineData("#fff;background-image:url(https://evil.example/x)")]
    [InlineData("#ff8800\n")]
    [InlineData("expression(alert(1))")]
    public void Style_AnythingElse_IsCurrentColor_AndNeverAppears(string? color)
    {
        var style = TintedIconCss.Style(Pole, color);

        style.Should().StartWith("background-color:currentColor;-webkit-mask-image:url(\"https://gw.example/icons/pole.svg\")");
        if (!string.IsNullOrWhiteSpace(color)) style.Should().NotContain(color);
        Declarations(style).Should().HaveCount(3);
    }

    [Fact]
    public void Style_RequiresTheUrl() =>
        FluentActions.Invoking(() => TintedIconCss.Style(null!, "#fff")).Should().Throw<ArgumentNullException>();

    [Fact]
    public void Style_UsesTheAbsoluteUrl_AsGiven()
    {
        var style = TintedIconCss.Style(new Uri("http://localhost:5000/icons/a%20b.png?v=1&size=2#frag"), "#000");

        style.Should().Contain("url(\"http://localhost:5000/icons/a%20b.png?v=1&size=2#frag\")");
    }

    public static TheoryData<string> HostileUrls() =>
    [
        "https://gw.example/icons/pole.svg\");background-image:url(\"https://evil.example/x",
        "https://gw.example/icons/pole.svg?q=\")}body{background:red}",
        "https://gw.example/icons/a\\b.svg?x=\\\")",
        "https://gw.example/icons/pole.svg?x=%22)%3Bcolor:red",
        "https://gw.example/icons/pole.svg?x=a\"b'c(d)e;f",
        "https://gw.example/icons/po\nle.svg?x=1\r\n2",
        "https://gw.example/icons/pole.svg?x=\f\")",
        "https://gw.example/icons/pole.svg#\"),url(\"https://evil.example/y",
    ];

    [Theory]
    [MemberData(nameof(HostileUrls))]
    public void Style_NoUrl_CanLeaveItsQuotedString(string url)
    {
        var style = TintedIconCss.Style(new Uri(url), "#123456");

        Declarations(style).Should().Equal("background-color:#123456", "-webkit-mask-image:url(\"", "mask-image:url(\"");
        foreach (var mask in MaskUrls(style))
        {
            mask.Should().NotContainAny("\"", "\\", "\n", "\r", "\f");
            mask.Should().StartWith("https://gw.example/");
        }

        style.Count(c => c == '"').Should().Be(4, "only the two url(\"…\") strings' own quotes");
        style.Should().NotContain("evil.example\")", "no second url( ) is ever opened").And.NotContainAny("\n", "\r", "\f", "\\");
    }

    [Fact]
    public void Style_TheTwoMasks_AreTheSameUrl()
    {
        var masks = MaskUrls(TintedIconCss.Style(new Uri("https://gw.example/i.svg?a=\"b\""), "#fff")).ToList();

        masks.Should().HaveCount(2);
        masks[0].Should().Be(masks[1]);
    }

    // The declarations as a CSS parser splits them at the top level — the url("…") strings' contents cut off, so a ';'
    // inside a string isn't a split (a string that ended early would show here as an extra declaration).
    private static List<string> Declarations(string style)
    {
        var result = new List<string>();
        var current = new System.Text.StringBuilder();
        var inString = false;
        foreach (var c in style)
        {
            if (c == '"') { inString = !inString; if (inString) current.Append(c); continue; }
            if (inString) continue;
            if (c == ';') { result.Add(current.ToString()); current.Clear(); continue; }
            if (c != ')') current.Append(c);
        }

        if (current.Length > 0) result.Add(current.ToString());
        return result;
    }

    private static IEnumerable<string> MaskUrls(string style)
    {
        const string open = "url(\"";
        var at = 0;
        while ((at = style.IndexOf(open, at, StringComparison.Ordinal)) >= 0)
        {
            var start = at + open.Length;
            var end = style.IndexOf("\")", start, StringComparison.Ordinal);
            yield return style[start..end];
            at = end;
        }
    }
}
