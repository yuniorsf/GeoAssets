using FluentAssertions;
using GeoAssets.Identity.Authentication;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace GeoAssets.Identity.Tests.Authentication;

/// <summary>XD01-544: <c>{section}:LastKnownGoodLifetime</c>, the grace a bearer-validating host gives a retired signing key.</summary>
public sealed class LastKnownGoodLifetimeTests
{
    private static IConfigurationSection Section(string? value)
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal) { ["AzureAdCiam:TenantId"] = "t" };
        if (value is not null) settings["AzureAdCiam:LastKnownGoodLifetime"] = value;
        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build().GetSection("AzureAdCiam");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void WhenAbsentOrBlank_ItIsFiveMinutes(string? value)
    {
        LastKnownGoodLifetime.Resolve(Section(value)).Should().Be(TimeSpan.FromMinutes(5)).And.Be(LastKnownGoodLifetime.Default);
    }

    [Theory]
    [InlineData("00:05:00", 300)]
    [InlineData(" 00:00:01 ", 1)]
    [InlineData("01:00:00", 3600)]
    [InlineData("1.00:00:00", 86400)]
    public void APositiveTimeSpan_IsTaken(string value, int expectedSeconds)
    {
        LastKnownGoodLifetime.Resolve(Section(value)).Should().Be(TimeSpan.FromSeconds(expectedSeconds));
    }

    [Theory]
    [InlineData("00:00:00")]
    [InlineData("-00:05:00")]
    [InlineData("5m")]
    [InlineData("five minutes")]
    public void AZeroNegativeOrUnparsableValue_IsRefused_NamingTheKey(string value)
    {
        var resolve = () => LastKnownGoodLifetime.Resolve(Section(value));

        resolve.Should().Throw<InvalidOperationException>()
            .WithMessage("'AzureAdCiam:LastKnownGoodLifetime' must be a positive time span*")
            .Which.Message.Should().Contain(value);
    }

    [Fact]
    public void ANullSection_IsRefused()
    {
        var resolve = () => LastKnownGoodLifetime.Resolve(null!);

        resolve.Should().Throw<ArgumentNullException>();
    }
}
