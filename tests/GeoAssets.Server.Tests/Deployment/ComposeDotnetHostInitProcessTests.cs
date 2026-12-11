using FluentAssertions;
using Xunit;

namespace GeoAssets.Server.Tests.Deployment;

/// <summary>
/// XD01-623: every image starts <c>dotnet &lt;App&gt;.dll</c> as its entrypoint, so without an init process the host is PID 1
/// of its container — and Linux applies no default signal action to PID 1, so .NET's abort on an unhandled startup
/// exception never ends the process: it spins at 100 % CPU and Docker, which restarts only an exited container, never
/// restarts it (the COELBA silo after the 2026-12-07 Docker restart). Every Compose service that runs a .NET host from this
/// repository's images therefore sets <c>init: true</c>, and the long-lived stacks restart it <c>unless-stopped</c>.
/// </summary>
[Trait("Category", "Architecture")]
public sealed class ComposeDotnetHostInitProcessTests
{
    private const string TestStackFile = "docker-compose.test.yaml";

    [Fact]
    public void EveryDotnetHostService_RunsWithAnInitProcess()
    {
        var hosts = DotnetHostServices().ToList();

        hosts.Select(h => $"{h.File}:{h.Name}").Should().Contain(
            [
                "deploy/server/docker-compose.yaml:server",
                "deploy/server/docker-compose.yaml:gateway",
                "deploy/server/docker-compose.yaml:ipbilling-server",
                "deploy/server/docker-compose.yaml:fieldservice-server",
                "deploy/distributor-silo/docker-compose.yaml:kernel-silo",
                "deploy/neutral-operator/docker-compose.yaml:neutral-operator",
                "deploy/docker-compose.test.yaml:server",
                "deploy/docker-compose.test.yaml:server-cemar",
                "deploy/docker-compose.test.yaml:server-coelba",
                "deploy/docker-compose.test.yaml:neutral-operator",
                "deploy/docker-compose.test.yaml:fieldservice",
                "deploy/docker-compose.test.yaml:gateway",
            ],
            "the kernel, the silos, the gateway and the vertical hosts all run a dotnet entrypoint");
        foreach (var host in hosts)
        {
            RunsWithInit(host).Should().BeTrue("{0} ({1}) must not run dotnet as PID 1", host.Name, host.File);
        }
    }

    [Fact]
    public void EveryLongLivedDotnetHostService_RestartsUnlessStopped()
    {
        var hosts = DotnetHostServices()
            .Where(h => !h.File.EndsWith(TestStackFile, StringComparison.Ordinal))
            .ToList();

        hosts.Should().NotBeEmpty();
        foreach (var host in hosts)
        {
            host.Lines.Should().Contain("restart: unless-stopped",
                "{0} ({1}) must come back after a Docker restart, and after its own crash", host.Name, host.File);
        }
    }

    [Fact]
    public void TheWebImage_IsNotADotnetHost()
    {
        DotnetHostServices().Select(h => h.Name).Should().NotContain("web", "the Web image serves the client with nginx");
    }

    [Theory]
    [InlineData("services:\n  api:\n    build:\n      dockerfile: apps/Host/Dockerfile\n    init: true\n", true)]
    [InlineData("services:\n  api:\n    build:\n      dockerfile: apps/Host/Dockerfile\n    restart: unless-stopped\n", false)]
    [InlineData("services:\n  api:\n    build:\n      dockerfile: apps/Host/Dockerfile\n    init: false\n", false)]
    [InlineData("x-host: &host\n  init: true\n\nservices:\n  api:\n    <<: *host\n    build:\n      dockerfile: apps/Host/Dockerfile\n", true)]
    [InlineData("x-host: &host\n  restart: \"no\"\n\nservices:\n  api:\n    <<: *host\n    build:\n      dockerfile: apps/Host/Dockerfile\n", false)]
    public void InitTrue_IsReadFromTheServiceOrAnAnchorItMerges(string compose, bool runsWithInit)
    {
        ArgumentNullException.ThrowIfNull(compose);

        var service = ParseServices("test.yaml", compose).Single();

        RunsWithInit(service).Should().Be(runsWithInit);
    }

    [Fact]
    public void AServiceRunningAnImageAnotherServiceBuildsFromADotnetDockerfile_IsADotnetHost()
    {
        const string compose =
            "services:\n" +
            "  server:\n    image: test/server:local\n    build:\n      dockerfile: apps/Host/Dockerfile\n    init: true\n" +
            "  silo:\n    image: test/server:local\n" +
            "  db:\n    image: postgis/postgis:16-3.5\n";
        var services = ParseServices("test.yaml", compose);

        var hosts = DotnetHosts(services, dockerfile => string.Equals(dockerfile, "apps/Host/Dockerfile", StringComparison.Ordinal)).Select(s => s.Name);

        hosts.Should().BeEquivalentTo("server", "silo");
    }

    private static IEnumerable<ComposeService> DotnetHostServices()
    {
        var root = FindRepositoryRoot();
        var deploy = Path.Combine(root, "deploy");
        var services = Directory.EnumerateFiles(deploy, "*.y*ml", SearchOption.AllDirectories)
            .Where(f => Path.GetFileName(f).Contains("compose", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .SelectMany(f => ParseServices(Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText(f)))
            .ToList();

        return DotnetHosts(services, dockerfile => HasDotnetEntrypoint(Path.Combine(root, dockerfile)));
    }

    private static IEnumerable<ComposeService> DotnetHosts(IReadOnlyList<ComposeService> services, Func<string, bool> isDotnetDockerfile)
    {
        var built = services.Where(s => s.Dockerfile is { } d && d.StartsWith("apps/", StringComparison.Ordinal) && isDotnetDockerfile(d)).ToList();
        var images = built.Select(s => s.Image).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return services.Where(s => built.Contains(s) || (s.Image is { } image && images.Contains(image)));
    }

    private static bool RunsWithInit(ComposeService service) => service.Lines.Contains("init: true", StringComparer.Ordinal);

    private static bool HasDotnetEntrypoint(string dockerfile) =>
        File.Exists(dockerfile) &&
        File.ReadAllLines(dockerfile).Select(l => l.Trim())
            .LastOrDefault(l => l.StartsWith("ENTRYPOINT", StringComparison.Ordinal)) is { } entrypoint &&
        entrypoint.Contains("\"dotnet\"", StringComparison.Ordinal);

    /// <summary>
    /// The services of a Compose file as their trimmed lines, with the lines of every top-level anchor they merge
    /// (<c>&lt;&lt;: *name</c>) — enough to read <c>init</c>, <c>restart</c>, <c>image</c> and <c>dockerfile</c> without a YAML parser.
    /// </summary>
    private static List<ComposeService> ParseServices(string file, string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var anchors = TopLevelBlocks(lines)
            .Where(b => b.Header.Contains(": &", StringComparison.Ordinal))
            .ToDictionary(b => b.Header[(b.Header.IndexOf(": &", StringComparison.Ordinal) + 3)..].Trim(), b => b.Body, StringComparer.Ordinal);
        var services = TopLevelBlocks(lines).FirstOrDefault(b => string.Equals(b.Header, "services:", StringComparison.Ordinal));
        if (services.Body is null)
            return [];

        var result = new List<ComposeService>();
        string? name = null;
        var body = new List<string>();
        foreach (var line in services.Body)
        {
            if (line.Length > 2 && line.StartsWith("  ", StringComparison.Ordinal) && line[2] != ' ' && line[2] != '#' && line.TrimEnd().EndsWith(':'))
            {
                if (name is not null)
                    result.Add(Service(file, name, body, anchors));
                name = line.Trim().TrimEnd(':');
                body = [];
            }
            else if (name is not null)
            {
                body.Add(line);
            }
        }

        if (name is not null)
            result.Add(Service(file, name, body, anchors));
        return result;
    }

    private static ComposeService Service(string file, string name, List<string> body, Dictionary<string, List<string>> anchors)
    {
        var lines = body.Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();
        foreach (var merge in lines.Where(l => l.StartsWith("<<: *", StringComparison.Ordinal)).ToList())
        {
            if (anchors.TryGetValue(merge["<<: *".Length..], out var anchor))
                lines.AddRange(anchor.Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')));
        }

        return new ComposeService(file, name, lines, Value(lines, "image:"), Value(lines, "dockerfile:"));
    }

    private static string? Value(List<string> lines, string key) =>
        lines.FirstOrDefault(l => l.StartsWith(key, StringComparison.Ordinal)) is { } line ? line[key.Length..].Trim() : null;

    private static IEnumerable<(string Header, List<string> Body)> TopLevelBlocks(string[] lines)
    {
        string? header = null;
        var body = new List<string>();
        foreach (var line in lines)
        {
            if (line.Length > 0 && line[0] != ' ' && line[0] != '#')
            {
                if (header is not null)
                    yield return (header, body);
                header = line.TrimEnd();
                body = [];
            }
            else if (header is not null)
            {
                body.Add(line);
            }
        }

        if (header is not null)
            yield return (header, body);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GeoAssets.sln")))
            directory = directory.Parent;

        return directory?.FullName ?? throw new InvalidOperationException("GeoAssets.sln not found above the test output directory.");
    }

    private sealed record ComposeService(string File, string Name, List<string> Lines, string? Image, string? Dockerfile);
}
