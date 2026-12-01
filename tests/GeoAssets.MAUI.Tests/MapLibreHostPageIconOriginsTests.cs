using FluentAssertions;
using GeoAssets.MAUI.Extensions;
using GeoAssets.MAUI.Services.Map;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.MAUI.Tests;

/// <summary>
/// XD01-509 — the MAUI host page's Content-Security-Policy for point marker icons
/// (<see cref="MapLibreHostPage.WidenContentSecurityPolicy(string, Uri, IReadOnlyCollection{string})"/>): the tile style's
/// origin (the gateway's) is added to <c>img-src</c>, each listed icon origin to <c>img-src</c> and <c>connect-src</c>, each
/// once (widening twice is widening once), every other directive untouched; a page without <c>img-src</c> is refused; the
/// MapLibre composition passes <c>MapInterop:MapLibre:IconOrigins</c> normalized, and a Leaflet mode still serves the page
/// unchanged.
/// </summary>
public sealed class MapLibreHostPageIconOriginsTests
{
    private const string Gateway = "https://gw.example.com:8443";

    private static string BundledHostPage => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "HostPage", "index.html"));

    private static Dictionary<string, List<string>> DirectivesOf(string page)
    {
        var start = page.IndexOf("content=\"", page.IndexOf("Content-Security-Policy", StringComparison.Ordinal), StringComparison.Ordinal) + "content=\"".Length;
        var policy = page[start..page.IndexOf('"', start)];
        return policy.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => d.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            .ToDictionary(d => d[0], d => d.Skip(1).ToList(), StringComparer.Ordinal);
    }

    [Fact]
    public void WithoutIconOrigins_TheTileOriginIsAddedToImgSrc_AndConnectSrc()
    {
        var original = BundledHostPage;
        var before = DirectivesOf(original);

        var after = DirectivesOf(MapLibreHostPage.WidenContentSecurityPolicy(original, new Uri(Gateway + "/tiles/style.json"), []));

        after["img-src"].Should().Equal([.. before["img-src"], Gateway]);
        after["connect-src"].Should().Equal([.. before["connect-src"], Gateway]);
        after["worker-src"].Should().Equal("blob:");
    }

    [Fact]
    public void TheIconOrigins_AreAddedToImgSrcAndConnectSrc_InOrder_AndEveryOtherDirectiveIsUntouched()
    {
        var original = BundledHostPage;
        var before = DirectivesOf(original);

        var after = DirectivesOf(MapLibreHostPage.WidenContentSecurityPolicy(
            original, new Uri(Gateway), ["https://icons.example.test", "https://cdn.example.test:8443"]));

        after["img-src"].Should().Equal([.. before["img-src"], Gateway, "https://icons.example.test", "https://cdn.example.test:8443"]);
        after["connect-src"].Should().Equal([.. before["connect-src"], Gateway, "https://icons.example.test", "https://cdn.example.test:8443"]);
        foreach (var directive in before.Keys.Except(["img-src", "connect-src", "worker-src"], StringComparer.Ordinal))
            after[directive].Should().Equal(before[directive], directive + " is untouched: no script or style origin is added");
    }

    [Fact]
    public void AnOriginAlreadyThere_IsNotAddedAgain_IgnoringCase()
    {
        var page = """<meta http-equiv="Content-Security-Policy" content="default-src 'self'; img-src 'self' HTTPS://ICONS.example.test; connect-src 'self' https://gw.example.com" />""";

        var after = DirectivesOf(MapLibreHostPage.WidenContentSecurityPolicy(
            page, new Uri("https://gw.example.com"), ["https://icons.example.test", "https://icons.example.test"]));

        after["img-src"].Should().Equal("'self'", "HTTPS://ICONS.example.test", "https://gw.example.com");
        after["connect-src"].Should().Equal("'self'", "https://gw.example.com", "https://icons.example.test");
    }

    [Fact]
    public void WideningTwice_IsWideningOnce()
    {
        string[] icons = ["https://icons.example.test"];
        var once = MapLibreHostPage.WidenContentSecurityPolicy(BundledHostPage, new Uri(Gateway), icons);

        MapLibreHostPage.WidenContentSecurityPolicy(once, new Uri(Gateway), icons).Should().Be(once);
    }

    [Fact]
    public void APageWithoutImgSrc_IsRefused_AndTheOriginsAreRequired()
    {
        var page = """<meta http-equiv="Content-Security-Policy" content="default-src 'self'; connect-src 'self'" />""";

        FluentActions.Invoking(() => MapLibreHostPage.WidenContentSecurityPolicy(page, new Uri(Gateway), []))
            .Should().Throw<InvalidOperationException>().WithMessage("*img-src*");
        FluentActions.Invoking(() => MapLibreHostPage.WidenContentSecurityPolicy(page, new Uri(Gateway), null!))
            .Should().Throw<ArgumentNullException>();
        MapLibreHostPage.WidenContentSecurityPolicy(page, new Uri(Gateway)).Should().NotBeNullOrEmpty("the two-argument overload never needs img-src");
    }

    private static IConfiguration Configuration(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["GeoAssetsServer:BaseUrl"] = Gateway,
            }.Concat(values.Select(v => KeyValuePair.Create(v.Key, (string?)v.Value))))
            .Build();

    private static MauiHostPage HostPageOf(IServiceCollection services) =>
        services.Single(d => d.ServiceType == typeof(MauiHostPage)).ImplementationInstance.Should().BeOfType<MauiHostPage>().Subject;

    [Fact]
    public void TheMapLibreComposition_WidensTheHostPage_ForTheConfiguredIconOrigins_Normalized()
    {
        var services = new ServiceCollection();
        services.AddMauiMapLibreMode(Configuration(
            ("MapInterop:RenderMode", "MapLibre"),
            ("MapInterop:MapLibre:IconOrigins:0", "https://Icons.example.test/, https://*.bad.test"),
            ("MapInterop:MapLibre:IconOrigins:1", "https://cdn.example.test:8443")));

        var directives = DirectivesOf(HostPageOf(services).Transform!(BundledHostPage));

        directives["img-src"].Should().EndWith(new[] { Gateway, "https://icons.example.test", "https://cdn.example.test:8443" });
        directives["connect-src"].Should().EndWith(new[] { Gateway, "https://icons.example.test", "https://cdn.example.test:8443" });
        directives.Values.SelectMany(v => v).Should().NotContain(s => s.Contains("bad.test", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Leaflet")]
    [InlineData("Canvas")]
    public void ALeafletMode_WithIconOrigins_StillServesThePageUnchanged(string renderMode)
    {
        var services = new ServiceCollection();
        services.AddMauiMapLibreMode(Configuration(("MapInterop:RenderMode", renderMode), ("MapInterop:MapLibre:IconOrigins:0", "https://icons.example.test")));

        HostPageOf(services).Should().BeSameAs(MauiHostPage.Unchanged);
    }
}
