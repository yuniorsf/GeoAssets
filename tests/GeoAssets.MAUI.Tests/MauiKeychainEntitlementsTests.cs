using System.Xml;
using System.Xml.Linq;
using FluentAssertions;
using Xunit;

namespace GeoAssets.MAUI.Tests;

/// <summary>
/// XD01-596: a signed iOS/Mac Catalyst build carries the keychain access groups of SecureStorage and MSAL's token
/// cache from the project's own entitlements files, and an unsigned build carries none. These checks read the
/// repository files only; the signing itself is checked on a device (docs/runbooks/maui-device-verification.md).
/// </summary>
public sealed class MauiKeychainEntitlementsTests
{
    private static readonly string[] ExpectedGroups =
    [
        "$(AppIdentifierPrefix)com.geoassets.app",
        "$(AppIdentifierPrefix)com.microsoft.adalcache",
    ];

    [Theory]
    [InlineData("iOS")]
    [InlineData("MacCatalyst")]
    public void SignedEntitlements_ListAppGroupFirstThenMsalCache(string platform)
    {
        var path = Path.Combine(MauiDirectory(), "Platforms", platform, "Entitlements.Signed.plist");
        File.Exists(path).Should().BeTrue();

        var dict = LoadPlist(path).Root!.Element("dict")!;
        var keys = dict.Elements("key").Select(k => k.Value).ToList();
        keys.Should().Equal("keychain-access-groups");

        var groups = dict.Element("array")!.Elements("string").Select(s => s.Value).ToList();
        groups.Should().Equal(ExpectedGroups);
    }

    [Theory]
    [InlineData("iOS")]
    [InlineData("MacCatalyst")]
    public void PlatformFolder_HasNoEntitlementsPlist_WhichMauiWouldApplyToEveryBuild(string platform)
    {
        File.Exists(Path.Combine(MauiDirectory(), "Platforms", platform, "Entitlements.plist")).Should().BeFalse();
    }

    [Fact]
    public void Csproj_AppliesSignedEntitlementsOnlyToProfileOrDeviceBuilds_AndKeepsAnOverride()
    {
        var group = LoadCsproj().Descendants()
            .Where(e => string.Equals(e.Name.LocalName, "PropertyGroup", StringComparison.Ordinal))
            .Single(e => e.Elements().Any(p => string.Equals(p.Name.LocalName, "CodesignEntitlements", StringComparison.Ordinal)));

        var condition = (string?)group.Attribute("Condition") ?? string.Empty;
        condition.Should().Contain("'$(CodesignEntitlements)' == ''")
            .And.Contain("'$(CodesignProvision)' != ''")
            .And.Contain("$(RuntimeIdentifier.StartsWith('ios-'))");

        var targets = group.Elements()
            .ToDictionary(e => (string?)e.Attribute("Condition") ?? string.Empty, e => e.Value, StringComparer.Ordinal);
        targets.Should().BeEquivalentTo(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["$(TargetFramework.Contains('-ios'))"] = "Platforms/iOS/Entitlements.Signed.plist",
            ["$(TargetFramework.Contains('-maccatalyst'))"] = "Platforms/MacCatalyst/Entitlements.Signed.plist",
        });
    }

    private static XDocument LoadPlist(string path)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        using var reader = XmlReader.Create(path, settings);
        return XDocument.Load(reader);
    }

    private static XDocument LoadCsproj() =>
        XDocument.Load(Path.Combine(MauiDirectory(), "GeoAssets.MAUI.csproj"));

    private static string MauiDirectory() => Path.Combine(FindRepositoryRoot(), "apps", "GeoAssets.MAUI");

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GeoAssets.sln")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("GeoAssets.sln not found above the test output.");
    }
}
