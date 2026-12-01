using FluentAssertions;
using GeoAssets.Identity.Authentication;
using GeoAssets.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Options;
using Xunit;

namespace GeoAssets.Shared.Tests.Services;

/// <summary>
/// XD01-509 — where a marker icon may come from: <see cref="MapLibreOptions.TryNormalizeOrigin"/> and
/// <see cref="MapLibreOptions.IconOriginsOf"/> (exact <c>scheme://host[:port]</c> origins, several per entry, invalid ones
/// set apart) and <see cref="MarkerIconOrigins"/> (the page's origin, the gateway's and the listed ones — exactly; anything
/// else is never requested).
/// </summary>
public sealed class MarkerIconOriginsTests
{
    private static readonly Uri Page = new("https://app.example.test/geo/");

    // ── TryNormalizeOrigin ───────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("https://icons.example.test", "https://icons.example.test")]
    [InlineData("https://icons.example.test/", "https://icons.example.test")]
    [InlineData("  https://icons.example.test  ", "https://icons.example.test")]
    [InlineData("HTTPS://Icons.Example.TEST", "https://icons.example.test")]
    [InlineData("http://icons.example.test", "http://icons.example.test")]
    [InlineData("https://icons.example.test:443", "https://icons.example.test")]
    [InlineData("http://icons.example.test:80/", "http://icons.example.test")]
    [InlineData("https://icons.example.test:8443", "https://icons.example.test:8443")]
    [InlineData("http://localhost:5070", "http://localhost:5070")]
    [InlineData("https://[::1]:8443", "https://[::1]:8443")]
    [InlineData("https://10.0.0.5", "https://10.0.0.5")]
    public void TryNormalizeOrigin_AnOrigin_IsLowerCaseSchemeHostAndNonDefaultPort(string value, string expected)
    {
        MapLibreOptions.TryNormalizeOrigin(value, out var origin).Should().BeTrue();
        origin.Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("*")]
    [InlineData("https://*.example.test")]
    [InlineData("https://icons.example.test/*")]
    [InlineData("https://icons.example.test/icons")]
    [InlineData("https://icons.example.test/icons/")]
    [InlineData("https://icons.example.test/?v=1")]
    [InlineData("https://icons.example.test?")]
    [InlineData("https://icons.example.test#top")]
    [InlineData("https://icons.example.test#")]
    [InlineData("https://user@icons.example.test")]
    [InlineData("https://user:secret@icons.example.test")]
    [InlineData("icons.example.test")]
    [InlineData("//icons.example.test")]
    [InlineData("/icons")]
    [InlineData("ftp://icons.example.test")]
    [InlineData("data:image/png;base64,AAAA")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///etc/passwd")]
    [InlineData("https://")]
    public void TryNormalizeOrigin_AnythingElse_IsFalse_AndEmpty(string? value)
    {
        MapLibreOptions.TryNormalizeOrigin(value, out var origin).Should().BeFalse();
        origin.Should().BeEmpty();
    }

    // ── IconOriginsOf ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void IconOriginsOf_SplitsEachEntry_OnSpacesCommasSemicolonsAndLineBreaks_InOrder_OnceEach()
    {
        var origins = MapLibreOptions.IconOriginsOf(
            ["https://a.example.test, https://b.example.test;https://c.example.test", "https://d.example.test\thttps://e.example.test\r\nhttps://A.example.test/"],
            out var invalid);

        origins.Should().Equal(
            "https://a.example.test", "https://b.example.test", "https://c.example.test", "https://d.example.test", "https://e.example.test");
        invalid.Should().BeEmpty();
    }

    [Fact]
    public void IconOriginsOf_SetsTheInvalidPartsApart_KeepingTheValidOnes()
    {
        var origins = MapLibreOptions.IconOriginsOf(["https://ok.example.test https://*.bad.test", "not-an-origin", "https://ok2.example.test/path"], out var invalid);

        origins.Should().Equal("https://ok.example.test");
        invalid.Should().Equal("https://*.bad.test", "not-an-origin", "https://ok2.example.test/path");
    }

    [Fact]
    public void IconOriginsOf_NullBlankOrEmpty_IsNone()
    {
        MapLibreOptions.IconOriginsOf(null, out var invalid).Should().BeEmpty();
        invalid.Should().BeEmpty();
        MapLibreOptions.IconOriginsOf([null, "", "  ", ",, ;"], out invalid).Should().BeEmpty();
        invalid.Should().BeEmpty();
    }

    [Fact]
    public void IconOrigins_AreEmptyByDefault() => new MapLibreOptions().IconOrigins.Should().BeEmpty();

    // ── MarkerIconOrigins ────────────────────────────────────────────────────────────────────────────────────

    private static MarkerIconOrigins Origins(params string[] origins) => new(Page, origins);

    [Fact]
    public void Origins_ArePagesFirst_ThenTheListed_Normalized_OnceEach()
    {
        Origins("https://gw.example.test:8443/", "https://icons.example.test", "https://APP.example.test", "bad origin")
            .Origins.Should().BeEquivalentTo("https://app.example.test", "https://gw.example.test:8443", "https://icons.example.test");
    }

    [Theory]
    [InlineData("icons/pole.svg", "https://app.example.test/geo/icons/pole.svg")]
    [InlineData("/icons/pole.svg", "https://app.example.test/icons/pole.svg")]
    [InlineData("  /icons/pole.png  ", "https://app.example.test/icons/pole.png")]
    [InlineData("https://app.example.test/x/pole.svg?v=2", "https://app.example.test/x/pole.svg?v=2")]
    [InlineData("https://gw.example.test:8443/api/icons/pole.svg", "https://gw.example.test:8443/api/icons/pole.svg")]
    [InlineData("https://icons.example.test/pole.png", "https://icons.example.test/pole.png")]
    [InlineData("HTTPS://ICONS.example.test/pole.png", "https://icons.example.test/pole.png")]
    public void Resolve_ThePagesTheGatewaysOrAListedOrigin_IsTheAbsoluteUrl(string iconUrl, string expected)
    {
        var origins = Origins("https://gw.example.test:8443", "https://icons.example.test");

        origins.Resolve(iconUrl)!.AbsoluteUri.Should().Be(expected);
        origins.IsAllowed(iconUrl).Should().BeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("https://evil.example.test/pole.svg")]
    [InlineData("https://icons.example.test.evil.test/pole.svg")]
    [InlineData("https://sub.icons.example.test/pole.svg")]
    [InlineData("http://icons.example.test/pole.svg")]
    [InlineData("https://icons.example.test:8443/pole.svg")]
    [InlineData("https://gw.example.test/pole.svg")]
    [InlineData("http://app.example.test/geo/pole.svg")]
    [InlineData("//evil.example.test/pole.svg")]
    [InlineData("data:image/svg+xml;base64,PHN2Zz48L3N2Zz4=")]
    [InlineData("javascript:alert(1)")]
    [InlineData("blob:https://app.example.test/1234")]
    [InlineData("ftp://icons.example.test/pole.png")]
    [InlineData("file:///icons/pole.png")]
    public void Resolve_AnyOtherUrl_IsNull_AndNotAllowed(string? iconUrl)
    {
        var origins = Origins("https://gw.example.test:8443", "https://icons.example.test");

        origins.Resolve(iconUrl).Should().BeNull();
        origins.IsAllowed(iconUrl).Should().BeFalse();
    }

    [Fact]
    public void WithoutListedOrigins_OnlyThePagesOriginIsAllowed()
    {
        var origins = Origins();

        origins.Origins.Should().BeEquivalentTo("https://app.example.test");
        origins.IsAllowed("/icons/pole.svg").Should().BeTrue();
        origins.IsAllowed("https://gw.example.test/icons/pole.svg").Should().BeFalse();
    }

    [Fact]
    public void Constructor_RequiresThePageAndTheOrigins()
    {
        FluentActions.Invoking(() => new MarkerIconOrigins(null!, [])).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new MarkerIconOrigins(Page, null!)).Should().Throw<ArgumentNullException>();
    }

    private sealed class FixedNavigationManager : NavigationManager
    {
        public FixedNavigationManager(string baseUri) => Initialize(baseUri, baseUri);
    }

    [Fact]
    public void FromTheHost_AllowsThePage_TheGateway_AndTheConfiguredOrigins()
    {
        var options = new MapInteropOptions();
        options.MapLibre.IconOrigins.Add("https://icons.example.test, https://cdn.example.test:8443");
        var routes = new ApiScopeRoutes(new Uri("https://gw.example.test/"), "api://kernel/access_as_user");

        var origins = new MarkerIconOrigins(new FixedNavigationManager("https://app.example.test/"), Options.Create(options), routes);

        origins.Origins.Should().BeEquivalentTo("https://app.example.test", "https://gw.example.test", "https://icons.example.test", "https://cdn.example.test:8443");
    }

    [Fact]
    public void FromTheHost_WithoutRoutes_AllowsThePage_AndTheConfiguredOrigins()
    {
        var options = new MapInteropOptions();
        options.MapLibre.IconOrigins.Add("https://icons.example.test");

        var origins = new MarkerIconOrigins(new FixedNavigationManager("https://app.example.test/"), Options.Create(options));

        origins.Origins.Should().BeEquivalentTo("https://app.example.test", "https://icons.example.test");
        origins.IsAllowed("https://gw.example.test/pole.svg").Should().BeFalse();
    }

    [Fact]
    public void FromTheHost_RequiresTheNavigationAndTheOptions()
    {
        FluentActions.Invoking(() => new MarkerIconOrigins(null!, Options.Create(new MapInteropOptions()))).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new MarkerIconOrigins(new FixedNavigationManager("https://app.example.test/"), null!))
            .Should().Throw<ArgumentNullException>();
    }
}
