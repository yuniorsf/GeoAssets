using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using FluentAssertions;
using Xunit;
using Xunit.Abstractions;

namespace GeoAssets.Provider.Integration.Tests.Linux;

/// <summary>
/// XD01-529 — the GDAL and Shapefile provider suites (GeoAssets.Provider.Gdal.Tests, GeoAssets.Provider.Shapefile.Tests,
/// the versioned fixtures of <c>tests/fixtures/providers/</c> included) run again inside a Linux container, on the
/// bundled MaxRev GDAL runtime's linux-&lt;arch&gt; natives, so macOS-vs-Linux native drift fails this suite. The same run as
/// <c>scripts/test-providers-linux.sh</c>: <c>mcr.microsoft.com/dotnet/sdk:10.0</c> executing
/// <c>scripts/providers-linux/run-in-container.sh</c>, the checkout bind-mounted read-only, the host's NuGet packages
/// read-only as a fallback folder, the build inside the container (removed afterwards).
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Providers")]
public sealed class LinuxNativeProviderChecksTests(ITestOutputHelper output)
{
    private const string DefaultImage = "mcr.microsoft.com/dotnet/sdk:10.0";

    /// <summary>A cold restore and build of the two suites included; a warm run takes a few minutes.</summary>
    private static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(30);

    [Fact]
    public async Task TheGdalAndShapefileSuites_PassInALinuxContainer()
    {
        var builder = new ContainerBuilder(Environment.GetEnvironmentVariable("PROVIDERS_LINUX_IMAGE") is { Length: > 0 } image ? image : DefaultImage)
            .WithBindMount(RepositoryRoot.Path, "/src", AccessMode.ReadOnly)
            .WithEntrypoint("bash")
            .WithCommand("/src/scripts/providers-linux/run-in-container.sh");
        var packages = Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } configured
            ? configured
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        if (Directory.Exists(packages))
            builder = builder.WithBindMount(packages, "/nuget-fallback", AccessMode.ReadOnly);

        await using var container = builder.Build();
        using var timeout = new CancellationTokenSource(RunTimeout);
        await container.StartAsync(timeout.Token);
        var exitCode = await container.GetExitCodeAsync(timeout.Token);
        var (stdout, stderr) = await container.GetLogsAsync(timestampsEnabled: false, ct: timeout.Token);
        output.WriteLine(stdout);
        output.WriteLine(stderr);

        exitCode.Should().Be(0, "every test of both suites passes on Linux:{0}{1}{2}", Environment.NewLine, stdout, stderr);
        stdout.Should().MatchRegex(@"providers-linux: Linux (aarch64|x86_64)", "the suites ran on a Linux runtime");
        stdout.Should().MatchRegex(@"Passed!\s+- Failed:\s+0, Passed:\s+[1-9]\d*, .* - GeoAssets\.Provider\.Gdal\.Tests\.dll");
        stdout.Should().MatchRegex(@"Passed!\s+- Failed:\s+0, Passed:\s+[1-9]\d*, .* - GeoAssets\.Provider\.Shapefile\.Tests\.dll");
    }
}
