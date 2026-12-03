namespace GeoAssets.E2E.ServiceOrders.Infrastructure;

/// <summary>
/// Where the running test stack is, read from the <c>E2E_*</c> variables <c>scripts/test-e2e.sh</c> exports
/// (deploy/test/README.md, "Plugging in XD01-532 / 533 / 534"). Without <c>E2E_GATEWAY_URL</c> there is no stack and every
/// test of this assembly skips.
/// </summary>
internal sealed record E2ESettings(
    Uri GatewayUrl,
    Uri TokenEndpoint,
    string? CaCertificatePath,
    string ClientId,
    string ClientSecret,
    string Password,
    string ServiceCallerClientId,
    string ServiceCallerSecret,
    string ComposeProject,
    string ComposeFile,
    string ArtifactsDirectory,
    bool ObservabilityExport)
{
    public const string GatewayUrlVariable = "E2E_GATEWAY_URL";

    /// <summary>Why the tests skip when no stack is configured.</summary>
    public const string NotConfiguredReason =
        "No end-to-end stack: E2E_GATEWAY_URL is not set. Run `scripts/test-e2e.sh --suite orders` (deploy/test/README.md).";

    public static bool IsConfigured => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(GatewayUrlVariable));

    /// <summary>True when the stack was started with <c>--observability</c> (every host exports OTLP to grafana/otel-lgtm).</summary>
    public static bool IsObservabilityExported =>
        string.Equals(Environment.GetEnvironmentVariable("E2E_OTLP_EXPORT"), "true", StringComparison.OrdinalIgnoreCase);

    public static E2ESettings FromEnvironment()
    {
        var gateway = Required(GatewayUrlVariable);
        var authority = Variable("E2E_IDP_AUTHORITY", "https://localhost:18085/e2e00000-0000-4000-8000-000000000531");
        var repoRoot = FindRepositoryRoot();

        return new E2ESettings(
            new Uri(gateway.TrimEnd('/') + "/", UriKind.Absolute),
            new Uri(Variable("E2E_TOKEN_ENDPOINT", authority.TrimEnd('/') + "/oauth2/v2.0/token"), UriKind.Absolute),
            Environment.GetEnvironmentVariable("E2E_IDP_CA_CERT"),
            Variable("E2E_CLIENT_ID", "geoassets-e2e"),
            Variable("E2E_CLIENT_SECRET", "geoassets-e2e-secret"),
            Variable("E2E_PASSWORD", "E2e-Passw0rd!"),
            Variable("E2E_SERVICE_CALLER_CLIENT_ID", "a6000000-0000-4000-8000-000000000526"),
            Variable("E2E_SERVICE_CALLER_SECRET", "geoassets-service-caller-secret"),
            Variable("E2E_COMPOSE_PROJECT", "geoassets-test"),
            Variable("E2E_COMPOSE_FILE", Path.Combine(repoRoot, "deploy", "docker-compose.test.yaml")),
            Variable("E2E_ARTIFACTS_DIR", Path.Combine(repoRoot, "TestResults", "e2e")),
            IsObservabilityExported);
    }

    private static string Required(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException(NotConfiguredReason);

    private static string Variable(string name, string fallback) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : fallback;

    /// <summary>The checkout this assembly was built in (the directory holding GeoAssets.sln), else the working directory.</summary>
    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "GeoAssets.sln")))
                return directory.FullName;
        }

        return Directory.GetCurrentDirectory();
    }
}
