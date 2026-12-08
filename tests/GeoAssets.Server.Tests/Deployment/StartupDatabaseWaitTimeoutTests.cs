using FluentAssertions;
using GeoAssets.Persistence.Postgres;
using GeoAssets.Workflow.Hosting;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace GeoAssets.Server.Tests.Deployment;

/// <summary>XD01-624: how long the kernel and NeutralOperator.Server wait for their database at startup.</summary>
public sealed class StartupDatabaseWaitTimeoutTests
{
    [Fact]
    public void Unset_IsTheDefaultMinute()
    {
        StartupDatabaseHostExtensions.StartupWaitTimeout(Configuration(null)).Should().Be(PostgresStartupWait.DefaultTimeout)
            .And.Be(TimeSpan.FromSeconds(60));
    }

    [Theory]
    [InlineData("00:00:30", 30)]
    [InlineData("00:02:00", 120)]
    [InlineData("00:00:00", 0)]
    public void ATimeSpan_IsTheTimeout(string value, int seconds)
    {
        StartupDatabaseHostExtensions.StartupWaitTimeout(Configuration(value)).Should().Be(TimeSpan.FromSeconds(seconds));
    }

    [Theory]
    [InlineData("sixty")]
    [InlineData("-00:00:01")]
    public void AnInvalidValue_FailsTheStartup_NamingTheSetting(string value)
    {
        var read = () => StartupDatabaseHostExtensions.StartupWaitTimeout(Configuration(value));

        read.Should().Throw<InvalidOperationException>().WithMessage($"*{StartupDatabaseHostExtensions.TimeoutKey}*'{value}'*");
    }

    private static IConfiguration Configuration(string? value) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal) { [StartupDatabaseHostExtensions.TimeoutKey] = value })
            .Build();
}
