using System.Xml;
using System.Xml.Linq;
using FluentAssertions;
using GeoAssets.MAUI.Services.Identity;
using Xunit;

namespace GeoAssets.MAUI.Tests;

/// <summary>
/// XD01-621: the Android app crashed at launch because ConnectivitySyncTrigger reads Connectivity.Current, which MAUI
/// refuses unless the manifest declares ACCESS_NETWORK_STATE; and cleartext HTTP may reach the device's own loopback
/// only (a local stack through adb reverse); the sign-in redirect's activity is MSAL.NET's, declared through a subclass
/// because its Java name is generated; and the host page must leave starting Blazor to BlazorWebView, whose Android
/// bridge exists only once the page has loaded. These checks read the repository files only.
/// </summary>
public sealed class AndroidManifestTests
{
    private static readonly XNamespace Android = "http://schemas.android.com/apk/res/android";

    [Fact]
    public void Manifest_DeclaresNetworkState_BecauseTheAppReadsConnectivityAtStartup()
    {
        File.ReadAllText(Path.Combine(MauiDirectory(), "Services", "Offline", "ConnectivitySyncTrigger.cs"))
            .Should().Contain("Connectivity.Current");

        Permissions().Should().Contain("android.permission.ACCESS_NETWORK_STATE");
    }

    [Fact]
    public void Manifest_UsesTheNetworkSecurityConfig()
    {
        var application = LoadXml(ManifestPath()).Root!.Element("application")!;
        ((string?)application.Attribute(Android + "networkSecurityConfig")).Should().Be("@xml/network_security_config");
    }

    [Fact]
    public void NetworkSecurityConfig_AllowsCleartextToLoopbackOnly()
    {
        var root = LoadXml(Path.Combine(AndroidDirectory(), "Resources", "xml", "network_security_config.xml")).Root!;

        ((string?)root.Element("base-config")?.Attribute("cleartextTrafficPermitted")).Should().Be("false");

        var permitted = root.Elements("domain-config")
            .Where(c => string.Equals((string?)c.Attribute("cleartextTrafficPermitted"), "true", StringComparison.Ordinal))
            .SelectMany(c => c.Elements("domain"))
            .ToList();
        permitted.Select(d => d.Value).Should().BeEquivalentTo("localhost", "127.0.0.1");
        permitted.Should().OnlyContain(d => string.Equals((string?)d.Attribute("includeSubdomains"), "false", StringComparison.Ordinal));
    }

    [Fact]
    public void HostPage_LeavesStartingBlazorToTheWebView()
    {
        var page = File.ReadAllText(Path.Combine(MauiDirectory(), "wwwroot", "index.html"));

        page.Should().Contain("_framework/blazor.webview.js\" autostart=\"false\"");
        page.Should().NotContain("Blazor.start(");
    }

    [Fact]
    public void Manifest_DeclaresNoMsalActivityByName_WhoseJavaNameIsGenerated()
    {
        LoadXml(ManifestPath()).Descendants("activity")
            .Select(a => (string?)a.Attribute(Android + "name") ?? string.Empty)
            .Should().NotContain(name => name.Contains("BrowserTabActivity", StringComparison.Ordinal));
    }

    [Fact]
    public void RedirectActivity_SubclassesMsalAndFiltersTheAppsRedirectUri()
    {
        var redirect = new Uri(MauiMsalSettings.RedirectUriFor("com.geoassets.app"));
        var source = File.ReadAllText(Path.Combine(AndroidDirectory(), "MsalRedirectActivity.cs"));

        source.Should().Contain(": BrowserTabActivity")
            .And.Contain("[Activity(Exported = true)]")
            .And.Contain("Intent.ActionView")
            .And.Contain("Intent.CategoryBrowsable")
            .And.Contain($"DataScheme = \"{redirect.Scheme}\"")
            .And.Contain($"DataHost = \"{redirect.Host}\"");
    }

    [Fact]
    public void Manifest_QueriesTheImageCaptureIntent_SoMediaPickerFindsACameraOnAndroid11AndLater()
    {
        // XD01-660: without it, package visibility hides every camera app and no photo or barcode can be captured.
        var actions = LoadXml(ManifestPath()).Root!.Elements("queries").Elements("intent").Elements("action")
            .Select(a => (string?)a.Attribute(Android + "name"));

        actions.Should().Contain("android.media.action.IMAGE_CAPTURE");
    }

    private static List<string> Permissions() =>
        LoadXml(ManifestPath()).Root!.Elements("uses-permission")
            .Select(p => (string?)p.Attribute(Android + "name") ?? string.Empty)
            .ToList();

    private static XDocument LoadXml(string path)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        using var reader = XmlReader.Create(path, settings);
        return XDocument.Load(reader);
    }

    private static string ManifestPath() => Path.Combine(AndroidDirectory(), "AndroidManifest.xml");

    private static string AndroidDirectory() => Path.Combine(MauiDirectory(), "Platforms", "Android");

    private static string MauiDirectory() => Path.Combine(FindRepositoryRoot(), "apps", "GeoAssets.MAUI");

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GeoAssets.sln")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("GeoAssets.sln not found above the test output.");
    }
}
