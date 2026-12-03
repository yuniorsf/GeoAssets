using FluentAssertions;
using GeoAssets.Identity.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace GeoAssets.FieldService.Server.Tests;

/// <summary>
/// XD01-544: FieldService.Server's bearer validation gives the configuration manager JwtBearer builds the
/// <c>AzureAdCiam:LastKnownGoodLifetime</c> — 5 minutes by default instead of IdentityModel's one hour — as the kernel and
/// the other vertical hosts do, and refuses a lifetime that is not a positive time span when it is composed.
/// </summary>
public sealed class LastKnownGoodLifetimeWiringTests
{
    private static IConfiguration Ciam(string? lastKnownGoodLifetime)
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["AzureAdCiam:Instance"] = "https://contoso.ciamlogin.com/",
            ["AzureAdCiam:TenantId"] = "11111111-2222-3333-4444-555555555555",
            ["AzureAdCiam:ClientId"] = "66666666-7777-8888-9999-aaaaaaaaaaaa",
        };
        if (lastKnownGoodLifetime is not null) settings["AzureAdCiam:LastKnownGoodLifetime"] = lastKnownGoodLifetime;
        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }

    private static BaseConfigurationManager ConfigurationManagerOf(IConfiguration configuration)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(configuration);
        services.AddGeoAssetsAuthentication(configuration);

        using var provider = services.BuildServiceProvider();
        var jwtBearer = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get(JwtBearerDefaults.AuthenticationScheme);
        return jwtBearer.ConfigurationManager.Should().BeAssignableTo<BaseConfigurationManager>().Subject;
    }

    [Fact]
    public void WithoutTheSetting_TheLastKnownGoodLifetime_IsFiveMinutes()
    {
        var manager = ConfigurationManagerOf(Ciam(lastKnownGoodLifetime: null));

        manager.LastKnownGoodLifetime.Should().Be(TimeSpan.FromMinutes(5)).And.Be(LastKnownGoodLifetime.Default);
        manager.UseLastKnownGoodConfiguration.Should().BeTrue();
    }

    [Fact]
    public void TheConfiguredLastKnownGoodLifetime_IsApplied()
    {
        ConfigurationManagerOf(Ciam("00:02:00")).LastKnownGoodLifetime.Should().Be(TimeSpan.FromMinutes(2));
    }

    [Fact]
    public void AnInvalidLastKnownGoodLifetime_FailsTheComposition()
    {
        var services = new ServiceCollection();

        var compose = () => services.AddGeoAssetsAuthentication(Ciam("00:00:00"));

        compose.Should().Throw<InvalidOperationException>().WithMessage("*AzureAdCiam:LastKnownGoodLifetime*");
    }
}
