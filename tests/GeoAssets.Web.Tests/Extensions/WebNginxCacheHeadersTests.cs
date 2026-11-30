using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace GeoAssets.Web.Tests.Extensions;

/// <summary>
/// XD01-487: the Web container's <c>nginx.conf</c> revalidates every URL that is stable between builds (<c>location /</c>,
/// <c>Cache-Control: no-cache</c>) and caches only the fingerprinted <c>_framework</c> files for a year, never on an error answer.
/// </summary>
public sealed class WebNginxCacheHeadersTests
{
    private sealed record Location(string Modifier, string Pattern, string Body);

    private static readonly Regex Comment = new(@"#[^\r\n]*", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex LocationBlock = new(
        @"location\s+(?:(?<modifier>~\*|~|=|\^~)\s+)?(?<pattern>""[^""]*""|\S+)\s*\{(?<body>[^{}]*)\}",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
        TimeSpan.FromSeconds(1));

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GeoAssets.sln")))
            directory = directory.Parent;

        return directory?.FullName ?? throw new InvalidOperationException("GeoAssets.sln was not found above the test output.");
    }

    private static string Config() => Comment.Replace(
        File.ReadAllText(Path.Combine(Root(), "apps", "GeoAssets.Web", "nginx.conf")),
        string.Empty);

    private static List<Location> Locations() => LocationBlock.Matches(Config())
        .Select(match =>
        {
            var pattern = match.Groups["pattern"].Value;
            if (pattern.Length >= 2 && pattern[0] == '"' && pattern[^1] == '"')
                pattern = pattern[1..^1];
            return new Location(match.Groups["modifier"].Value, pattern, match.Groups["body"].Value);
        })
        .ToList();

    private static Location RegexLocation() => Locations().Where(l => string.Equals(l.Modifier, "~", StringComparison.Ordinal)).Should().ContainSingle().Subject;

    private static Regex FingerprintPattern() => new(RegexLocation().Pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    [Fact]
    public void TheRootLocation_RevalidatesWithNoCache_OnEveryAnswer_AndKeepsTheSpaFallback()
    {
        var root = Locations().Where(l => l.Modifier.Length == 0 && string.Equals(l.Pattern, "/", StringComparison.Ordinal)).Should().ContainSingle().Subject;

        root.Body.Should().Contain("add_header Cache-Control \"no-cache\" always;");
        root.Body.Should().Contain("try_files $uri $uri/ /index.html;");
    }

    [Theory]
    [InlineData("/_framework/GeoAssets.Core.pizlrft6ny.wasm")]
    [InlineData("/_framework/GeoAssets.IpBilling.kgkxjvspjh.wasm")]
    [InlineData("/_framework/Microsoft.Extensions.Http.fwjurlrqri.wasm")]
    [InlineData("/_framework/dotnet.native.8k2xg3pq1v.wasm")]
    [InlineData("/_framework/dotnet.runtime.0a1b2c3d4e.js")]
    [InlineData("/_framework/icudt_CJK.z9y8x7w6v5.dat")]
    public void TheFingerprintLocation_MatchesAFingerprintedFrameworkFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        FingerprintPattern().IsMatch(path).Should().BeTrue();
    }

    [Theory]
    [InlineData("/_framework/blazor.webassembly.js")]
    [InlineData("/_framework/dotnet.js")]
    [InlineData("/index.html")]
    [InlineData("/")]
    [InlineData("/appsettings.Production.json")]
    [InlineData("/_content/GeoAssets.Shared/js/geoassets.js")]
    [InlineData("/_content/GeoAssets.Shared/js/geoassets.maplibre.js")]
    [InlineData("/_content/GeoAssets.Shared/css/geoassets.css")]
    [InlineData("/js/session-activity.js")]
    [InlineData("/assets")]
    [InlineData("/js/GeoAssets.Core.pizlrft6ny.wasm")]
    public void TheFingerprintLocation_DoesNotMatchAStableUrl(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        FingerprintPattern().IsMatch(path).Should().BeFalse();
    }

    [Fact]
    public void TheFingerprintLocation_IsImmutable_NotOnErrors_AndNeverFallsBackToIndexHtml()
    {
        var body = RegexLocation().Body;

        body.Should().Contain("add_header Cache-Control \"public, max-age=31536000, immutable\";");
        body.Should().NotContain("always");
        body.Should().MatchRegex(@"try_files\s+\$uri\s+=404;");
        body.Should().NotContain("index.html");
    }

    [Fact]
    public void TheServerBlock_HasNoAddHeaderOutsideItsLocations()
    {
        var outside = LocationBlock.Replace(Config(), string.Empty);

        outside.Should().NotContain("add_header");
    }
}
