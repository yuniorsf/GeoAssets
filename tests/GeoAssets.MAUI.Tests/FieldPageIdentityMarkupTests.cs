using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace GeoAssets.MAUI.Tests;

/// <summary>
/// XD01-685: the field pages name what they show — the order by its title, another organization by its name (else
/// <c>common.otherOrganization</c>), the pole by its name (else <c>common.unnamedAsset</c>) — through the shared
/// <c>EntityIdentity</c>, the raw ids only as its copy badge. The pages call the device's location services directly
/// (<c>Microsoft.Maui.Devices.Sensors</c>, also through <c>MauiPoleCensusGateway</c>), which the plain-.NET test project
/// cannot compile, so these checks read the pages' markup, as <see cref="FieldWorkPageLayoutTests"/> does.
/// </summary>
public sealed partial class FieldPageIdentityMarkupTests
{
    private const string Execution = "Pages/FieldWorkExecution.razor";
    private const string Census = "Pages/PoleCensusInspection.razor";

    [Fact]
    public void FieldWorkExecution_NamesTheOrderByItsTitle_WithItsIdAsABadge()
    {
        var tags = EntityIdentityTags(Markup(Execution));

        tags.Should().Contain(tag => Binds(tag, "Label", @"_order\.Title") && Binds(tag, "Id", @"_order\.Id"));
    }

    [Fact]
    public void FieldWorkExecution_NamesAnotherOwnersOrganization_OrFallsBackToOtherOrganization_WithItsIdAsABadge()
    {
        var tags = EntityIdentityTags(Markup(Execution));

        tags.Should().Contain(tag =>
            Binds(tag, "Label", @"_order\.OrganizationName")
            && Binds(tag, "Id", @"_?otherOwner\b[^""]*")
            && tag.Contains("Fallback=", StringComparison.Ordinal)
            && tag.Contains("common.otherOrganization", StringComparison.Ordinal));
    }

    [Fact]
    public void PoleCensusInspection_NamesThePole_OrFallsBackToUnnamedAsset_WithItsIdAsABadge()
    {
        var tags = EntityIdentityTags(Markup(Census));

        tags.Should().Contain(tag =>
            Binds(tag, "Label", @"_pole\.Properties\.Name")
            && Binds(tag, "Id", @"_pole\.Id")
            && tag.Contains("Fallback=", StringComparison.Ordinal)
            && tag.Contains("common.unnamedAsset", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(Execution, @"@\(?_order\.Id\b")]
    [InlineData(Execution, @"@\(?_?otherOwner\b")]
    [InlineData(Census, @"@\(?_pole\.Id\b")]
    [InlineData(Census, @"@\(?PoleId\b")]
    public void TheRawId_IsNeverRenderedAsText(string page, string rawExpression)
    {
        var outsideIdentity = CopyableIdBadgeTag().Replace(EntityIdentityTag().Replace(Markup(page), string.Empty), string.Empty);

        Regex.IsMatch(outsideIdentity, rawExpression, RegexOptions.None, TimeSpan.FromSeconds(5))
            .Should().BeFalse("only EntityIdentity or CopyableIdBadge may show {0} (as a copy badge)", rawExpression);
    }

    [Fact]
    public void PoleCensusInspection_ALookupError_NamesNoRawPoleId_TheIdBeingABadge()
    {
        var codeBehind = File.ReadAllText(Path.Combine(MauiDirectory(), Census + ".cs"));

        codeBehind.Should().NotContain("{PoleId}", "the lookup error is visible text");
        CopyableIdBadgeTag().Matches(Markup(Census)).Select(m => Whitespace().Replace(m.Value, " "))
            .Should().Contain(tag => Binds(tag, "Value", "PoleId"));
    }

    [Theory]
    [InlineData(Execution)]
    [InlineData(Census)]
    public void ThePage_CanLocalizeItsFallbacks(string page)
    {
        var text = File.ReadAllText(Path.Combine(MauiDirectory(), page));
        var codeBehind = File.ReadAllText(Path.Combine(MauiDirectory(), page + ".cs"));

        (Regex.IsMatch(text, @"@inherits\s+[\w.]*LocalizedComponentBase", RegexOptions.None, TimeSpan.FromSeconds(5))
            || Regex.IsMatch(text, @"@inject\s+[\w.]*IJsonStringLocalizer\s+L\b", RegexOptions.None, TimeSpan.FromSeconds(5))
            || Regex.IsMatch(codeBehind, @"IJsonStringLocalizer\s+L\b", RegexOptions.None, TimeSpan.FromSeconds(5))
            || Regex.IsMatch(codeBehind, @":\s*[\w.]*LocalizedComponentBase", RegexOptions.None, TimeSpan.FromSeconds(5)))
            .Should().BeTrue("{0} renders L[...] fallbacks", page);
    }

    /// <summary>Whether <paramref name="tag"/> binds <paramref name="parameter"/> to the C# expression <paramref name="expression"/> (<c>@x</c> or <c>@(x)</c>).</summary>
    private static bool Binds(string tag, string parameter, string expression) =>
        Regex.IsMatch(tag, $@"\b{parameter}=""@\(?{expression}\)?""", RegexOptions.None, TimeSpan.FromSeconds(5));

    private static IReadOnlyList<string> EntityIdentityTags(string markup) =>
        [.. EntityIdentityTag().Matches(markup).Select(m => Whitespace().Replace(m.Value, " "))];

    /// <summary>The page's markup without its Razor comments.</summary>
    private static string Markup(string page) =>
        RazorComment().Replace(File.ReadAllText(Path.Combine(MauiDirectory(), page)), string.Empty);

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

    [GeneratedRegex(@"<EntityIdentity\b.*?/>", RegexOptions.Singleline, matchTimeoutMilliseconds: 5000)]
    private static partial Regex EntityIdentityTag();

    [GeneratedRegex(@"<CopyableIdBadge\b.*?/>", RegexOptions.Singleline, matchTimeoutMilliseconds: 5000)]
    private static partial Regex CopyableIdBadgeTag();

    [GeneratedRegex(@"\s+", RegexOptions.None, matchTimeoutMilliseconds: 5000)]
    private static partial Regex Whitespace();
}
