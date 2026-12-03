using FluentAssertions;
using GeoAssets.Identity.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace GeoAssets.Server.Tests.Oidc;

/// <summary>
/// XD01-544: each host's bearer validation gives the configuration manager JwtBearer builds the
/// <c>AzureAdCiam:LastKnownGoodLifetime</c> — 5 minutes by default instead of IdentityModel's one hour — keeps
/// last-known-good configurations on, and refuses a lifetime that is not a positive time span when it is composed. No
/// metadata is read: the options are resolved, not used.
/// </summary>
public sealed class LastKnownGoodLifetimeWiringTests
{
    public static TheoryData<string> Hosts => new() { nameof(BearerHost.Kernel), nameof(BearerHost.NeutralOperator), nameof(BearerHost.IpBilling) };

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

    private static BaseConfigurationManager ConfigurationManagerOf(string host, IConfiguration configuration)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(configuration);
        BearerHosts.AddAuthentication(BearerHosts.Parse(host), services, configuration);

        using var provider = services.BuildServiceProvider();
        var jwtBearer = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get(JwtBearerDefaults.AuthenticationScheme);
        return jwtBearer.ConfigurationManager.Should().BeAssignableTo<BaseConfigurationManager>().Subject;
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public void WithoutTheSetting_TheLastKnownGoodLifetime_IsFiveMinutes(string host)
    {
        var manager = ConfigurationManagerOf(host, Ciam(lastKnownGoodLifetime: null));

        manager.LastKnownGoodLifetime.Should().Be(TimeSpan.FromMinutes(5)).And.Be(LastKnownGoodLifetime.Default);
        manager.UseLastKnownGoodConfiguration.Should().BeTrue("last-known-good configurations stay on, only shorter");
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public void TheConfiguredLastKnownGoodLifetime_IsApplied(string host)
    {
        ConfigurationManagerOf(host, Ciam("00:00:45")).LastKnownGoodLifetime.Should().Be(TimeSpan.FromSeconds(45));
    }

    [Theory]
    [InlineData(nameof(BearerHost.Kernel), "00:00:00")]
    [InlineData(nameof(BearerHost.Kernel), "-00:01:00")]
    [InlineData(nameof(BearerHost.Kernel), "five minutes")]
    [InlineData(nameof(BearerHost.NeutralOperator), "00:00:00")]
    [InlineData(nameof(BearerHost.IpBilling), "not-a-timespan")]
    public void AnInvalidLastKnownGoodLifetime_FailsTheComposition(string host, string value)
    {
        var services = new ServiceCollection();
        services.AddLogging();

        var compose = () => BearerHosts.AddAuthentication(BearerHosts.Parse(host), services, Ciam(value));

        compose.Should().Throw<InvalidOperationException>().WithMessage("*AzureAdCiam:LastKnownGoodLifetime*");
    }
}
