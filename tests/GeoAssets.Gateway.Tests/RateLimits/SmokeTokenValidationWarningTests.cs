using System.Reflection;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Xunit;

namespace GeoAssets.Gateway.Tests.RateLimits;

/// <summary>
/// XD01-572 — the release's smoke check (<c>deploy/helm/smoke.sh</c>) fails a release whose gateway logged the
/// "token validation is not configured" warning (CIAM model (b) check 1). It greps for a fixed text, so the gateway's
/// warning must keep starting with it: rewording the message breaks this test instead of silently disabling that check.
/// </summary>
public sealed class SmokeTokenValidationWarningTests
{
    private const string SmokeAssignment = "token_validation_warning='";

    [Fact]
    public void TheGatewaysWarning_StartsWithTheTextTheSmokeCheckLooksFor()
    {
        var assignment = File.ReadAllLines(Path.Combine(RepositoryRoot(), "deploy", "helm", "smoke.sh"))
            .SingleOrDefault(line => line.StartsWith(SmokeAssignment, StringComparison.Ordinal));
        assignment.Should().NotBeNull("smoke.sh defines token_validation_warning='…'");
        var smokeText = assignment![SmokeAssignment.Length..].TrimEnd().TrimEnd('\'');
        smokeText.Should().NotBeEmpty();

        var method = typeof(GatewayRateLimitPartitioning).GetMethod("LogValidationNotConfigured", BindingFlags.NonPublic | BindingFlags.Static);
        method.Should().NotBeNull("the gateway logs the warning through LogValidationNotConfigured");
        var message = method!.GetCustomAttribute<LoggerMessageAttribute>()!.Message;

        message.Should().StartWith(smokeText);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GeoAssets.sln")))
            directory = directory.Parent;

        directory.Should().NotBeNull("the solution root is above the test output");
        return directory!.FullName;
    }
}
