using FluentAssertions;
using GeoAssets.MAUI.Services.Identity;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace GeoAssets.MAUI.Tests;

public sealed class MauiMsalClientTests
{
    private const string ClientId = "11111111-2222-3333-4444-555555555555";
    private const string Authority = "https://contoso.ciamlogin.com/00000000-0000-0000-0000-000000000001";

    private static MauiMsalSettingsResult Read(string? clientId, string? authority)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["AzureAdCiamMaui:ClientId"] = clientId,
            ["AzureAdCiamMaui:Authority"] = authority,
        };
        return MauiMsalSettings.Read(new ConfigurationBuilder().AddInMemoryCollection(values).Build(), "com.geoassets.app");
    }

    [Fact]
    public void Create_Valid_BuildsApplicationWithExplicitRedirectUri()
    {
        var client = MauiMsalClient.Create(Read(ClientId, Authority));

        client.ConfigurationProblem.Should().BeNull();
        client.Application.Should().NotBeNull();
        client.Application!.AppConfig.RedirectUri.Should().Be("msauth.com.geoassets.app://auth");
        client.Application.AppConfig.ClientId.Should().Be(ClientId);
        client.GetRequiredApplication().Should().BeSameAs(client.Application);
    }

    [Fact]
    public void Create_Valid_InvokesConfigurePlatform()
    {
        var invoked = false;

        var client = MauiMsalClient.Create(Read(ClientId, Authority), configurePlatform: builder =>
        {
            invoked = true;
            return builder;
        });

        invoked.Should().BeTrue();
        client.Application.Should().NotBeNull();
    }

    [Fact]
    public void Create_Invalid_IsUnconfiguredWithTheProblem()
    {
        var result = Read(null, null);

        var client = MauiMsalClient.Create(result);

        client.Application.Should().BeNull();
        client.ConfigurationProblem.Should().Be(result.Problem);
    }

    [Fact]
    public void GetRequiredApplication_Unconfigured_ThrowsWithTheProblem()
    {
        var client = MauiMsalClient.Unconfigured("settings missing");

        client.Invoking(c => c.GetRequiredApplication())
            .Should().Throw<MauiAuthenticationNotConfiguredException>().WithMessage("settings missing");
    }

    [Fact]
    public void Unconfigured_BlankProblem_Throws() =>
        FluentActions.Invoking(() => MauiMsalClient.Unconfigured(" ")).Should().Throw<ArgumentException>();
}
