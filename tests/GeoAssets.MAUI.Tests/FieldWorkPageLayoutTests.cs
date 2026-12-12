using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace GeoAssets.MAUI.Tests;

/// <summary>
/// XD01-663: MainLayout's <c>.route-content</c> is a flex row, so a page with several top-level elements had them laid
/// side by side on a wide screen — the header fields in one row and the action button a full-height column at the right
/// edge. Each field-work page is one <c>.page-main</c> block (stacked, scrolling), with Bootstrap buttons.
/// </summary>
public sealed partial class FieldWorkPageLayoutTests
{
    [Theory]
    [InlineData("Pages/FieldWorkExecution.razor")]
    [InlineData("Pages/FieldWorkChecklist.razor")]
    [InlineData("Pages/PoleCensusInspection.razor")]
    public void ThePage_IsOnePageMainBlock(string page)
    {
        var markup = Markup(page);

        markup.Should().StartWith("<div class=\"page-main\">");
        ClosingIndexOfFirstDiv(markup).Should().Be(markup.Length, "nothing may follow the page's one block");
    }

    [Theory]
    [InlineData("Pages/FieldWorkExecution.razor")]
    [InlineData("Pages/FieldWorkChecklist.razor")]
    [InlineData("Pages/PoleCensusInspection.razor")]
    public void EveryButton_IsABootstrapButton(string page)
    {
        var buttons = ButtonTag().Matches(Markup(page)).Select(m => m.Value).ToList();

        buttons.Should().NotBeEmpty();
        buttons.Should().OnlyContain(tag => BootstrapButtonClass().IsMatch(tag));
    }

    /// <summary>The page's markup without its directives and Razor comments.</summary>
    private static string Markup(string page)
    {
        var text = File.ReadAllText(Path.Combine(MauiDirectory(), page));
        text = RazorComment().Replace(text, string.Empty);
        var lines = text.Split('\n').Where(l => !Directive().IsMatch(l));
        return string.Join('\n', lines).Trim();
    }

    /// <summary>The index just past the <c>&lt;/div&gt;</c> that closes the markup's first <c>&lt;div&gt;</c>.</summary>
    private static int ClosingIndexOfFirstDiv(string markup)
    {
        var depth = 0;
        foreach (Match tag in DivTag().Matches(markup))
        {
            depth += tag.Value.StartsWith("</", StringComparison.Ordinal) ? -1 : 1;
            if (depth == 0)
            {
                return tag.Index + tag.Length;
            }
        }

        return -1;
    }

    private static string MauiDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GeoAssets.sln")))
        {
            directory = directory.Parent;
        }

        directory.Should().NotBeNull("the tests run inside the repository");
        return Path.Combine(directory!.FullName, "apps", "GeoAssets.MAUI");
    }

    [GeneratedRegex(@"@\*.*?\*@", RegexOptions.Singleline, matchTimeoutMilliseconds: 5000)]
    private static partial Regex RazorComment();

    [GeneratedRegex(@"^\s*@(page|layout|attribute|using|inject|inherits|implements)\b", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 5000)]
    private static partial Regex Directive();

    [GeneratedRegex(@"</?div\b[^>]*>", RegexOptions.None, matchTimeoutMilliseconds: 5000)]
    private static partial Regex DivTag();

    [GeneratedRegex(@"<button\b[^>]*>", RegexOptions.None, matchTimeoutMilliseconds: 5000)]
    private static partial Regex ButtonTag();

    [GeneratedRegex(@"class=""[^""]*\bbtn btn-", RegexOptions.None, matchTimeoutMilliseconds: 5000)]
    private static partial Regex BootstrapButtonClass();
}
