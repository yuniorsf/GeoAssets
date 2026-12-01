using FluentAssertions;
using GeoAssets.Server.Modules.PostgresSpatial;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace GeoAssets.Server.Tests.FeatureCaches;

/// <summary>
/// XD01-508 — <see cref="FeatureCacheSyncOptions"/>, section <c>GeoAssets:FeatureCacheSync</c>: the defaults (enabled; 1 s
/// doubling up to 30 s) for what it leaves out, the values it sets (keys ignoring case, blank = default), and a startup
/// failure (<see cref="InvalidOperationException"/> naming the setting) for an unknown key, a value that can't be read, a
/// delay that isn't positive or a maximum below the first delay; <see cref="FeatureCacheSyncOptions.Validated"/> throws
/// <see cref="ArgumentOutOfRangeException"/> for the same delays.
/// </summary>
public sealed class FeatureCacheSyncOptionsTests
{
    [Fact]
    public void TheDefaults_AreEnabled_OneSecond_DoublingUpToThirty()
    {
        FeatureCacheSyncOptions.SectionName.Should().Be("GeoAssets:FeatureCacheSync");
        FeatureCacheSyncOptions.Default.Should().Be(new FeatureCacheSyncOptions
        {
            Enabled = true,
            ReconnectDelay = TimeSpan.FromSeconds(1),
            MaxReconnectDelay = TimeSpan.FromSeconds(30),
        });
    }

    [Fact]
    public void From_NoSection_IsTheDefaults()
    {
        FeatureCacheSyncOptions.From(Configuration()).Should().Be(FeatureCacheSyncOptions.Default);
    }

    [Fact]
    public void From_ReadsEverySetting()
    {
        var options = FeatureCacheSyncOptions.From(Configuration(
            ("Enabled", "false"), ("ReconnectDelay", "00:00:02"), ("MaxReconnectDelay", "00:01:00")));

        options.Should().Be(new FeatureCacheSyncOptions
        {
            Enabled = false,
            ReconnectDelay = TimeSpan.FromSeconds(2),
            MaxReconnectDelay = TimeSpan.FromMinutes(1),
        });
    }

    [Fact]
    public void From_KeysIgnoreCase_AndValuesTheirSurroundingSpace()
    {
        var options = FeatureCacheSyncOptions.From(Configuration(("enabled", " False "), ("RECONNECTDELAY", " 00:00:00.500 ")));

        options.Enabled.Should().BeFalse();
        options.ReconnectDelay.Should().Be(TimeSpan.FromMilliseconds(500));
        options.MaxReconnectDelay.Should().Be(FeatureCacheSyncOptions.Default.MaxReconnectDelay);
    }

    [Fact]
    public void From_ABlankValue_IsTheDefault()
    {
        FeatureCacheSyncOptions.From(Configuration(("Enabled", " "), ("ReconnectDelay", ""))).Should().Be(FeatureCacheSyncOptions.Default);
    }

    [Fact]
    public void From_EqualDelays_AreAccepted()
    {
        var options = FeatureCacheSyncOptions.From(Configuration(("ReconnectDelay", "00:00:05"), ("MaxReconnectDelay", "00:00:05")));

        options.MaxReconnectDelay.Should().Be(options.ReconnectDelay);
    }

    [Fact]
    public void From_AnUnknownKey_FailsTheStartup_NamingIt()
    {
        var act = () => FeatureCacheSyncOptions.From(Configuration(("ReconnectDelays", "00:00:02")));

        act.Should().Throw<InvalidOperationException>().WithMessage("*GeoAssets:FeatureCacheSync:ReconnectDelays*not a setting*");
    }

    [Theory]
    [InlineData("Enabled", "yes")]
    [InlineData("Enabled", "1")]
    [InlineData("ReconnectDelay", "soon")]
    [InlineData("MaxReconnectDelay", "30s")]
    public void From_AValueThatCantBeRead_FailsTheStartup_NamingIt(string key, string value)
    {
        var act = () => FeatureCacheSyncOptions.From(Configuration((key, value)));

        act.Should().Throw<InvalidOperationException>().WithMessage($"*GeoAssets:FeatureCacheSync:{key}*'{value}'*");
    }

    [Theory]
    [InlineData("ReconnectDelay", "00:00:00")]
    [InlineData("ReconnectDelay", "-00:00:01")]
    [InlineData("MaxReconnectDelay", "00:00:00.500")]
    public void From_AnInvalidDelay_FailsTheStartup_NamingIt(string key, string value)
    {
        var act = () => FeatureCacheSyncOptions.From(Configuration((key, value)));

        act.Should().Throw<InvalidOperationException>()
            .WithMessage($"*GeoAssets:FeatureCacheSync:{key}*invalid*")
            .WithInnerException<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void From_AMaximumBelowTheFirstDelay_FailsTheStartup()
    {
        var act = () => FeatureCacheSyncOptions.From(Configuration(("ReconnectDelay", "00:00:10"), ("MaxReconnectDelay", "00:00:05")));

        act.Should().Throw<InvalidOperationException>().WithMessage("*MaxReconnectDelay*");
    }

    [Fact]
    public void From_NoConfiguration_Throws()
    {
        var act = () => FeatureCacheSyncOptions.From(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Validated_AnswersValidOptions_Themselves()
    {
        var options = FeatureCacheSyncOptions.Default with { ReconnectDelay = TimeSpan.FromTicks(1), MaxReconnectDelay = TimeSpan.FromTicks(1) };

        options.Validated().Should().BeSameAs(options);
    }

    [Theory]
    [InlineData(0, 30_000, "ReconnectDelay")]
    [InlineData(-1, 30_000, "ReconnectDelay")]
    [InlineData(2_000, 1_000, "MaxReconnectDelay")]
    public void Validated_RefusesADelayThatIsNotPositive_OrAMaximumBelowTheFirst(int first, int maximum, string parameter)
    {
        var options = new FeatureCacheSyncOptions
        {
            ReconnectDelay = TimeSpan.FromMilliseconds(first),
            MaxReconnectDelay = TimeSpan.FromMilliseconds(maximum),
        };

        var act = () => options.Validated();

        act.Should().Throw<ArgumentOutOfRangeException>().Which.ParamName.Should().Be(parameter);
    }

    private static IConfiguration Configuration(params (string Key, string Value)[] settings) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>($"{FeatureCacheSyncOptions.SectionName}:{s.Key}", s.Value)))
            .Build();
}
