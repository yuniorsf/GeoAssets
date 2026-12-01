using FluentAssertions;
using GeoAssets.Core.Rendering;
using GeoAssets.Server.Tiles;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace GeoAssets.Server.Tests.Tiles;

/// <summary>
/// XD01-512 — <see cref="TileServingOptions.MaxRequestedProperties"/> from <c>GeoAssets:Tiles:MaxRequestedProperties</c>:
/// default <see cref="TileRequestedProperties.DefaultMaxCount"/>, any whole number in [0, 64], and a failed startup naming the
/// key for anything else; the section stays strict about unknown keys.
/// </summary>
public sealed class TileServingOptionsRequestedPropertiesTests
{
    private static IConfiguration Config(params (string Key, string Value)[] settings) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>($"{TileServingOptions.SectionKey}:{s.Key}", s.Value)))
            .Build();

    [Fact]
    public void WithoutTheKey_TheDefaultIsEight()
    {
        TileServingOptions.From(Config()).MaxRequestedProperties.Should().Be(TileRequestedProperties.DefaultMaxCount).And.Be(8);
        TileServingOptions.MaxRequestedPropertiesLimit.Should().Be(64);
    }

    [Theory]
    [InlineData("8", 8)]
    [InlineData("9", 9)]
    [InlineData("64", 64)]
    public void AWholeNumberInRange_IsRead(string value, int expected)
    {
        TileServingOptions.From(Config(("MaxRequestedProperties", value))).MaxRequestedProperties.Should().Be(expected);
    }

    [Fact]
    public void TheKey_IsReadIgnoringCase()
    {
        TileServingOptions.From(Config(("maxrequestedproperties", "12"))).MaxRequestedProperties.Should().Be(12);
    }

    [Theory]
    [InlineData("-1", "'GeoAssets:Tiles:MaxRequestedProperties' must be a number of properties in [8, 64]")]
    [InlineData("0", "'GeoAssets:Tiles:MaxRequestedProperties' must be a number of properties in [8, 64]")]
    [InlineData("7", "'GeoAssets:Tiles:MaxRequestedProperties' must be a number of properties in [8, 64]")]
    [InlineData("65", "'GeoAssets:Tiles:MaxRequestedProperties' must be a number of properties in [8, 64]")]
    [InlineData("eight", "'GeoAssets:Tiles:MaxRequestedProperties' must be a whole number")]
    [InlineData("2.5", "'GeoAssets:Tiles:MaxRequestedProperties' must be a whole number")]
    public void AnInvalidValue_FailsTheStartup_NamingTheKey(string value, string message)
    {
        var act = () => TileServingOptions.From(Config(("MaxRequestedProperties", value)));

        act.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain(message);
    }

    [Fact]
    public void ASection_WhereTheValueBelongs_FailsTheStartup()
    {
        var act = () => TileServingOptions.From(Config(("MaxRequestedProperties:Value", "8")));

        act.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain("'GeoAssets:Tiles:MaxRequestedProperties' must be a value, not a section");
    }

    [Fact]
    public void AMisspelledKey_FailsTheStartup()
    {
        var act = () => TileServingOptions.From(Config(("MaxRequestedProperty", "8")));

        act.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain("'GeoAssets:Tiles:MaxRequestedProperty' is not a setting of 'GeoAssets:Tiles'");
    }

    [Fact]
    public void TheRecordsDefault_IsTheContractsDefault()
    {
        var options = TileServingOptions.From(Config());

        (options with { MaxRequestedProperties = 2 }).MaxRequestedProperties.Should().Be(2);
        new TileServingOptions(options.MaxCachedZoom, options.MaxEvictedTilesPerWrite, options.CacheMaxBytes, options.Lod, options.Calibration, options.Budget)
            .MaxRequestedProperties.Should().Be(TileRequestedProperties.DefaultMaxCount);
    }
}
