using FluentAssertions;
using GeoAssets.MAUI.Services.Identity;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace GeoAssets.MAUI.Tests;

public sealed class MauiMsalSettingsTests
{
    private const string AppId = "com.geoassets.app";
    private const string ValidClientId = "11111111-2222-3333-4444-555555555555";
    private const string ValidAuthority = "https://contoso.ciamlogin.com/00000000-0000-0000-0000-000000000001";

    private static IConfiguration Config(string? clientId, string? authority)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (clientId is not null) values["AzureAdCiamMaui:ClientId"] = clientId;
        if (authority is not null) values["AzureAdCiamMaui:Authority"] = authority;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    [Fact]
    public void RedirectUriFor_UsesMsauthScheme() =>
        MauiMsalSettings.RedirectUriFor(AppId).Should().Be("msauth.com.geoassets.app://auth");

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void RedirectUriFor_BlankId_Throws(string id) =>
        FluentActions.Invoking(() => MauiMsalSettings.RedirectUriFor(id)).Should().Throw<ArgumentException>();

    [Fact]
    public void Read_Valid_ReturnsSettings()
    {
        var result = MauiMsalSettings.Read(Config(ValidClientId, ValidAuthority), AppId);

        result.Problem.Should().BeNull();
        result.Settings.Should().NotBeNull();
        result.Settings!.ClientId.Should().Be(ValidClientId);
        result.Settings.Authority.Should().Be(new Uri(ValidAuthority));
        result.Settings.RedirectUri.Should().Be("msauth.com.geoassets.app://auth");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("YOUR_MAUI_NATIVE_CLIENT_ID")]
    [InlineData("not-a-guid")]
    public void Read_BadClientId_NamesClientIdKey(string? clientId)
    {
        var result = MauiMsalSettings.Read(Config(clientId, ValidAuthority), AppId);

        result.Settings.Should().BeNull();
        result.Problem.Should().Contain("AzureAdCiamMaui:ClientId").And.NotContain("AzureAdCiamMaui:Authority");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://YOUR_TENANT_SUBDOMAIN.ciamlogin.com/YOUR_CIAM_TENANT_ID")]
    [InlineData("/relative/path")]
    [InlineData("http://contoso.ciamlogin.com/tenant")]
    public void Read_BadAuthority_NamesAuthorityKey(string? authority)
    {
        var result = MauiMsalSettings.Read(Config(ValidClientId, authority), AppId);

        result.Settings.Should().BeNull();
        result.Problem.Should().Contain("AzureAdCiamMaui:Authority").And.NotContain("AzureAdCiamMaui:ClientId");
    }

    [Fact]
    public void Read_BothBad_NamesBothKeys()
    {
        var result = MauiMsalSettings.Read(Config(null, null), AppId);

        result.Settings.Should().BeNull();
        result.Problem.Should().Contain("AzureAdCiamMaui:ClientId").And.Contain("AzureAdCiamMaui:Authority");
    }

    [Fact]
    public void Read_ShippedAppSettings_IsUnconfigured()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GeoAssets.sln")))
            root = root.Parent;
        root.Should().NotBeNull();

        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(root!.FullName, "apps", "GeoAssets.MAUI", "appsettings.json"), optional: false)
            .Build();

        MauiMsalSettings.Read(configuration, AppId).Settings.Should().BeNull();
    }
}
