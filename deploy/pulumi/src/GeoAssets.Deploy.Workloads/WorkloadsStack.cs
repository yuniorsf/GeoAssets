using GeoAssets.Deploy.Core.Config;
using GeoAssets.Deploy.Core.Kubernetes;
using Pulumi;
using CoreInputs = Pulumi.Kubernetes.Types.Inputs.Core.V1;
using K8s = Pulumi.Kubernetes;
using K8sCore = Pulumi.Kubernetes.Core.V1;

namespace GeoAssets.Deploy.Workloads;

public sealed class WorkloadsStack : Stack
{
    [Output("deployedReleases")]
    public Output<string[]> DeployedReleases { get; }

    public WorkloadsStack()
    {
        var config = new Config();
        var mode = (config.Get("mode") ?? "azure").ToLowerInvariant();
        var isAzure = mode == "azure";
        var namespaceName = config.Get("namespace") ?? "geoassets";
        var helmChartsDir = Path.GetFullPath(config.Get("helmChartsDir") ?? "../../../helm");
        var extraValuesDir = Environment.GetEnvironmentVariable("GEOASSETS_EXTRA_VALUES_DIR")
            ?? config.Get("extraValuesDir");
        var digestsDir = Environment.GetEnvironmentVariable("GEOASSETS_DIGESTS_DIR")
            ?? config.Get("digestsDir");
        var imageTag = Environment.GetEnvironmentVariable("GEOASSETS_IMAGE_TAG")
            ?? config.Require("imageTag");
        var releaseDescription = Environment.GetEnvironmentVariable("GEOASSETS_RELEASE_DESCRIPTION")
            ?? config.Get("description")
            ?? imageTag;
        var pullAlways = string.Equals(
            Environment.GetEnvironmentVariable("GEOASSETS_PULL_ALWAYS") ?? config.Get("pullAlways"),
            "true",
            StringComparison.OrdinalIgnoreCase);
        var timeoutSeconds = config.GetInt32("timeoutSeconds") ?? 1800;
        var silos = config.GetObject<List<string>>("silos") ?? [];
        var enableFieldService = config.GetBoolean("enableFieldService") ?? true;
        var otelEnabled = config.GetBoolean("otelEnabled") ?? false;
        var otelChartVersion = config.Get("otelChartVersion") ?? "0.122.0";
        var podCidr = config.Get("podCidr") ?? "10.244.0.0/16";

        var onlyReleasesRaw = Environment.GetEnvironmentVariable("GEOASSETS_ONLY_RELEASES")
            ?? config.Get("onlyReleases");
        var onlyReleases = string.IsNullOrWhiteSpace(onlyReleasesRaw)
            ? null
            : new HashSet<string>(
                onlyReleasesRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                StringComparer.Ordinal);

        var kubeContext = config.Get("kubeContext");
        var providerArgs = new K8s.ProviderArgs();
        if (!string.IsNullOrWhiteSpace(kubeContext))
        {
            providerArgs.Context = kubeContext;
        }

        var k8sProvider = new K8s.Provider("k8s", providerArgs);
        var k8sComponentOpts = new ComponentResourceOptions { Provider = k8sProvider };
        var k8sCustomOpts = new CustomResourceOptions { Provider = k8sProvider };

        string registry;
        Input<string>? tenantId = null;
        Input<string>? sharedVaultName = null;
        Input<string>? kernelIdentityClientId = null;
        Input<string>? neutralOperatorIdentityClientId = null;
        Input<string>? fieldServiceIdentityClientId = null;
        Dictionary<string, (Input<string> VaultName, Input<string> IdentityClientId)>? siloInfra = null;
        HelmEnvironmentContext envContext;

        if (isAzure)
        {
            var explicitRegistry = Environment.GetEnvironmentVariable("GEOASSETS_REGISTRY") ?? config.Get("registry");
            if (!string.IsNullOrWhiteSpace(explicitRegistry))
            {
                registry = explicitRegistry.TrimEnd('/');
            }
            else
            {
                var sharedRef = new StackReference(config.Require("sharedStackRef"));
                registry = sharedRef.GetValueAsync("registryLoginServer").GetAwaiter().GetResult()?.ToString()?.TrimEnd('/')
                    ?? throw new InvalidOperationException("sharedStackRef did not export 'registryLoginServer'.");
            }

            var infraRef = new StackReference(config.Require("infraStackRef"));
            tenantId = infraRef.RequireOutput("tenantId").Apply(v => v?.ToString() ?? string.Empty);
            sharedVaultName = infraRef.RequireOutput("keyVaultName").Apply(v => v?.ToString() ?? string.Empty);
            kernelIdentityClientId = infraRef.RequireOutput("kernelIdentityClientId").Apply(v => v?.ToString() ?? string.Empty);
            neutralOperatorIdentityClientId = infraRef.RequireOutput("neutralOperatorIdentityClientId").Apply(v => v?.ToString() ?? string.Empty);
            fieldServiceIdentityClientId = infraRef.RequireOutput("fieldServiceIdentityClientId").Apply(v => v?.ToString() ?? string.Empty);

            var webIp = infraRef.GetValueAsync("webBackendIpAddress").GetAwaiter().GetResult()?.ToString();
            var gwIp = infraRef.GetValueAsync("gatewayBackendIpAddress").GetAwaiter().GetResult()?.ToString();
            var addressSpace = config.Get("addressSpace")
                ?? (Deployment.Instance.StackName.Equals("production", StringComparison.OrdinalIgnoreCase)
                    ? "10.40.0.0/16"
                    : "10.41.0.0/16");

            siloInfra = new Dictionary<string, (Input<string>, Input<string>)>(StringComparer.Ordinal);
            var siloHelmSpecs = new List<SiloHelmSpec>();
            var silosOutput = infraRef.RequireOutput("silos");
            foreach (var siloName in silos)
            {
                ConfigValidators.ValidateSiloName(siloName);
                var capturedSilo = siloName;
                var siloVault = silosOutput.Apply(raw => ExtractSiloField(raw, capturedSilo, "keyVaultName"));
                var siloClientId = silosOutput.Apply(raw => ExtractSiloField(raw, capturedSilo, "identityClientId"));
                siloInfra[siloName] = (siloVault, siloClientId);
                siloHelmSpecs.Add(new SiloHelmSpec(siloName, $"{siloName}.local"));
            }

            envContext = HelmEnvironmentContext.ForAzure(
                Deployment.Instance.StackName,
                addressSpace,
                siloHelmSpecs,
                podCidr,
                webIp,
                gwIp,
                otelEnabled);
        }
        else
        {
            registry = (Environment.GetEnvironmentVariable("GEOASSETS_REGISTRY") ?? config.Require("registry")).TrimEnd('/');
            var siloHelmSpecs = silos
                .Select(static name => new SiloHelmSpec(name, $"{name}.local", HelmEnvironmentContext.DefaultKindCoelbaOrgId))
                .ToList();
            envContext = HelmEnvironmentContext.ForKind(registry, siloHelmSpecs);
        }

        // Strongly-typed C# base values (replaces deploy/helm/environments/*.yaml and deploy/helm/kind/values/*.yaml).
        var typedValues = HelmValuesBuilders.BuildAll(envContext);

        // Ensure namespace exists with Pod Security Standards restricted labels in Azure mode.
        Resource? namespaceResource = null;
        if (isAzure)
        {
            namespaceResource = new K8sCore.Namespace("geoassets-ns", new CoreInputs.NamespaceArgs
            {
                Metadata = new Pulumi.Kubernetes.Types.Inputs.Meta.V1.ObjectMetaArgs
                {
                    Name = namespaceName,
                    Labels =
                    {
                        { "pod-security.kubernetes.io/enforce", "restricted" },
                        { "pod-security.kubernetes.io/enforce-version", "latest" },
                        { "pod-security.kubernetes.io/warn", "restricted" },
                        { "pod-security.kubernetes.io/audit", "restricted" },
                        { "app.kubernetes.io/part-of", "geoassets" },
                        { "app.kubernetes.io/managed-by", "pulumi" }
                    }
                }
            }, k8sCustomOpts);
        }

        if (otelEnabled)
        {
            var otelValuesDir = Path.GetFullPath(Path.Combine(helmChartsDir, "..", "otel", "kubernetes", "values"));
            var otelValues = Directory.Exists(otelValuesDir)
                ? Directory.GetFiles(otelValuesDir, "*.yaml").OrderBy(static f => f, StringComparer.Ordinal).ToList()
                : new List<string>();
            _ = new OtelCollectorComponent("otel", new OtelCollectorComponentArgs(
                "observability",
                otelChartVersion,
                otelValues), k8sComponentOpts);
        }

        bool ShouldDeploy(string release) => onlyReleases is null || onlyReleases.Contains(release);
        string? DigestFor(string imageName) => ReadDigest(digestsDir, imageName);
        var migrationsDigest = DigestFor("migrations");
        var migrationsRepo = $"{registry}/geoassets/migrations";

        var deployed = new List<Output<string>>();
        var coreReleases = new List<Resource>();

        // 1. Shared Kernel
        GeoAssetsReleaseComponent? kernelRelease = null;
        if (ShouldDeploy("kernel"))
        {
            var deps = new List<Resource>();
            if (namespaceResource is not null)
            {
                deps.Add(namespaceResource);
            }

            if (isAzure && sharedVaultName is not null && tenantId is not null && kernelIdentityClientId is not null)
            {
                var kernelSpc = new SecretProviderClassComponent("spc-kernel", new SecretProviderClassComponentArgs(
                    "kernel-secrets",
                    namespaceName,
                    "kernel-secrets",
                    sharedVaultName,
                    tenantId,
                    kernelIdentityClientId,
                    [
                        new SecretSyncMapping("kernel-connection-string", "connectionString"),
                        new SecretSyncMapping("kernel-servicebus-connection-string", "serviceBusConnectionString")
                    ]), WithDeps(k8sProvider, deps));
                deps.Add(kernelSpc);
            }

            kernelRelease = new GeoAssetsReleaseComponent("release-kernel", new GeoAssetsReleaseArgs(
                ReleaseName: "kernel",
                ChartPath: Path.Combine(helmChartsDir, "geoassets-kernel"),
                Namespace: namespaceName,
                ImageRepository: $"{registry}/geoassets/server",
                ImageTag: imageTag,
                ImageDigest: DigestFor("server"),
                HasMigrations: true,
                MigrationsRepository: migrationsRepo,
                MigrationsDigest: migrationsDigest,
                ValuesFilePaths: [],
                BaseValues: typedValues["kernel"],
                ExtraValuesFilePaths: ResolveExtraValuesFiles(extraValuesDir, "kernel"),
                WorkloadIdentityClientId: kernelIdentityClientId,
                PullAlways: pullAlways,
                TimeoutSeconds: timeoutSeconds,
                Description: releaseDescription), WithDeps(k8sProvider, deps));

            deployed.Add(kernelRelease.ReleaseName);
            coreReleases.Add(kernelRelease);
        }

        // 2. Distributor Silos (after shared kernel, before gateway)
        foreach (var siloName in silos)
        {
            var releaseName = $"silo-{siloName}";
            if (!ShouldDeploy(releaseName))
            {
                continue;
            }

            var deps = new List<Resource>();
            if (namespaceResource is not null)
            {
                deps.Add(namespaceResource);
            }

            if (kernelRelease is not null)
            {
                deps.Add(kernelRelease);
            }

            Input<string>? siloClientId = null;
            if (isAzure && siloInfra is not null && tenantId is not null && siloInfra.TryGetValue(siloName, out var info))
            {
                siloClientId = info.IdentityClientId;
                var siloSpc = new SecretProviderClassComponent($"spc-{releaseName}", new SecretProviderClassComponentArgs(
                    $"{releaseName}-secrets",
                    namespaceName,
                    $"{releaseName}-secrets",
                    info.VaultName,
                    tenantId,
                    info.IdentityClientId,
                    [
                        new SecretSyncMapping("geoassets-connection-string", "connectionString"),
                        new SecretSyncMapping("servicebus-connection-string", "serviceBusConnectionString")
                    ]), WithDeps(k8sProvider, deps));
                deps.Add(siloSpc);
            }

            var siloRelease = new GeoAssetsReleaseComponent($"release-{releaseName}", new GeoAssetsReleaseArgs(
                ReleaseName: releaseName,
                ChartPath: Path.Combine(helmChartsDir, "geoassets-kernel"),
                Namespace: namespaceName,
                ImageRepository: $"{registry}/geoassets/server",
                ImageTag: imageTag,
                ImageDigest: DigestFor("server"),
                HasMigrations: true,
                MigrationsRepository: migrationsRepo,
                MigrationsDigest: migrationsDigest,
                ValuesFilePaths: [Path.Combine(helmChartsDir, "geoassets-kernel", $"values-{releaseName}.yaml")],
                BaseValues: typedValues[releaseName],
                ExtraValuesFilePaths: ResolveExtraValuesFiles(extraValuesDir, releaseName),
                WorkloadIdentityClientId: siloClientId,
                PullAlways: pullAlways,
                TimeoutSeconds: timeoutSeconds,
                Description: releaseDescription), WithDeps(k8sProvider, deps));

            deployed.Add(siloRelease.ReleaseName);
            coreReleases.Add(siloRelease);
        }

        // 3. Neutral Operator
        if (ShouldDeploy("neutral-operator"))
        {
            var deps = new List<Resource>(coreReleases);
            if (namespaceResource is not null)
            {
                deps.Add(namespaceResource);
            }

            if (isAzure && sharedVaultName is not null && tenantId is not null && neutralOperatorIdentityClientId is not null)
            {
                var noSpc = new SecretProviderClassComponent("spc-neutral-operator", new SecretProviderClassComponentArgs(
                    "neutral-operator-secrets",
                    namespaceName,
                    "neutral-operator-secrets",
                    sharedVaultName,
                    tenantId,
                    neutralOperatorIdentityClientId,
                    [
                        new SecretSyncMapping("neutral-operator-connection-string", "connectionString"),
                        new SecretSyncMapping("neutral-operator-servicebus-connection-string", "serviceBusConnectionString"),
                        new SecretSyncMapping("neutral-operator-service-auth-client-secret", "serviceAuthClientSecret")
                    ]), WithDeps(k8sProvider, deps));
                deps.Add(noSpc);
            }

            var noRelease = new GeoAssetsReleaseComponent("release-neutral-operator", new GeoAssetsReleaseArgs(
                ReleaseName: "neutral-operator",
                ChartPath: Path.Combine(helmChartsDir, "geoassets-neutral-operator"),
                Namespace: namespaceName,
                ImageRepository: $"{registry}/geoassets/neutral-operator",
                ImageTag: imageTag,
                ImageDigest: DigestFor("neutral-operator"),
                HasMigrations: true,
                MigrationsRepository: migrationsRepo,
                MigrationsDigest: migrationsDigest,
                ValuesFilePaths: [],
                BaseValues: typedValues["neutral-operator"],
                ExtraValuesFilePaths: ResolveExtraValuesFiles(extraValuesDir, "neutral-operator"),
                WorkloadIdentityClientId: neutralOperatorIdentityClientId,
                PullAlways: pullAlways,
                TimeoutSeconds: timeoutSeconds,
                Description: releaseDescription), WithDeps(k8sProvider, deps));

            deployed.Add(noRelease.ReleaseName);
            coreReleases.Add(noRelease);
        }

        // 4. FieldService (XD01-617)
        if (enableFieldService && ShouldDeploy("field-service"))
        {
            var deps = new List<Resource>(coreReleases);
            if (namespaceResource is not null)
            {
                deps.Add(namespaceResource);
            }

            if (isAzure && sharedVaultName is not null && tenantId is not null && fieldServiceIdentityClientId is not null)
            {
                var fsSpc = new SecretProviderClassComponent("spc-field-service", new SecretProviderClassComponentArgs(
                    "field-service-secrets",
                    namespaceName,
                    "field-service-secrets",
                    sharedVaultName,
                    tenantId,
                    fieldServiceIdentityClientId,
                    [
                        new SecretSyncMapping("field-service-connection-string", "connectionString"),
                        new SecretSyncMapping("field-service-service-auth-client-secret", "serviceAuthClientSecret")
                    ]), WithDeps(k8sProvider, deps));
                deps.Add(fsSpc);
            }

            var fsRelease = new GeoAssetsReleaseComponent("release-field-service", new GeoAssetsReleaseArgs(
                ReleaseName: "field-service",
                ChartPath: Path.Combine(helmChartsDir, "geoassets-fieldservice"),
                Namespace: namespaceName,
                ImageRepository: $"{registry}/geoassets/fieldservice",
                ImageTag: imageTag,
                ImageDigest: DigestFor("fieldservice"),
                HasMigrations: true,
                MigrationsRepository: migrationsRepo,
                MigrationsDigest: migrationsDigest,
                ValuesFilePaths: [],
                BaseValues: typedValues["field-service"],
                ExtraValuesFilePaths: ResolveExtraValuesFiles(extraValuesDir, "field-service"),
                WorkloadIdentityClientId: fieldServiceIdentityClientId,
                PullAlways: pullAlways,
                TimeoutSeconds: timeoutSeconds,
                Description: releaseDescription), WithDeps(k8sProvider, deps));

            deployed.Add(fsRelease.ReleaseName);
            coreReleases.Add(fsRelease);
        }

        // 5. Gateway
        GeoAssetsReleaseComponent? gatewayRelease = null;
        if (ShouldDeploy("gateway"))
        {
            var deps = new List<Resource>(coreReleases);
            if (namespaceResource is not null)
            {
                deps.Add(namespaceResource);
            }

            gatewayRelease = new GeoAssetsReleaseComponent("release-gateway", new GeoAssetsReleaseArgs(
                ReleaseName: "gateway",
                ChartPath: Path.Combine(helmChartsDir, "geoassets-gateway"),
                Namespace: namespaceName,
                ImageRepository: $"{registry}/geoassets/gateway",
                ImageTag: imageTag,
                ImageDigest: DigestFor("gateway"),
                HasMigrations: false,
                MigrationsRepository: null,
                MigrationsDigest: null,
                ValuesFilePaths: [],
                BaseValues: typedValues["gateway"],
                ExtraValuesFilePaths: ResolveExtraValuesFiles(extraValuesDir, "gateway"),
                PullAlways: pullAlways,
                TimeoutSeconds: timeoutSeconds,
                Description: releaseDescription), WithDeps(k8sProvider, deps));

            deployed.Add(gatewayRelease.ReleaseName);
        }

        // 6. Web
        if (ShouldDeploy("web"))
        {
            var deps = new List<Resource>();
            if (namespaceResource is not null)
            {
                deps.Add(namespaceResource);
            }

            if (gatewayRelease is not null)
            {
                deps.Add(gatewayRelease);
            }

            var webRelease = new GeoAssetsReleaseComponent("release-web", new GeoAssetsReleaseArgs(
                ReleaseName: "web",
                ChartPath: Path.Combine(helmChartsDir, "geoassets-web"),
                Namespace: namespaceName,
                ImageRepository: $"{registry}/geoassets/web",
                ImageTag: imageTag,
                ImageDigest: DigestFor("web"),
                HasMigrations: false,
                MigrationsRepository: null,
                MigrationsDigest: null,
                ValuesFilePaths: [],
                BaseValues: typedValues["web"],
                ExtraValuesFilePaths: ResolveExtraValuesFiles(extraValuesDir, "web"),
                PullAlways: pullAlways,
                TimeoutSeconds: timeoutSeconds,
                Description: releaseDescription), WithDeps(k8sProvider, deps));

            deployed.Add(webRelease.ReleaseName);
        }

        DeployedReleases = Output.All(deployed).Apply(static items => items.ToArray());
    }

    private static ComponentResourceOptions WithDeps(K8s.Provider provider, IReadOnlyList<Resource> deps)
    {
        var opts = new ComponentResourceOptions { Provider = provider };
        foreach (var dep in deps)
        {
            opts.DependsOn.Add(dep);
        }

        return opts;
    }

    private static List<string> ResolveExtraValuesFiles(string? extraValuesDir, string releaseName)
    {
        if (string.IsNullOrWhiteSpace(extraValuesDir))
        {
            return [];
        }

        var extraPath = Path.Combine(extraValuesDir, $"{releaseName}.yaml");
        return File.Exists(extraPath) ? [extraPath] : [];
    }

    private static string? ReadDigest(string? digestsDir, string imageName)
    {
        if (string.IsNullOrWhiteSpace(digestsDir))
        {
            return null;
        }

        var path = Path.Combine(digestsDir, imageName);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Expected image digest file '{path}' in digestsDir '{digestsDir}'.", path);
        }

        var digest = File.ReadAllText(path).Trim();
        ConfigValidators.ValidateDigest(digest, imageName);
        return digest;
    }

    private static string ExtractSiloField(object? rawSilos, string siloName, string fieldName)
    {
        if (rawSilos is IDictionary<string, object> dict
            && dict.TryGetValue(siloName, out var siloObj)
            && siloObj is IDictionary<string, object> siloDict
            && siloDict.TryGetValue(fieldName, out var fieldValue)
            && fieldValue is not null)
        {
            return fieldValue.ToString() ?? string.Empty;
        }

        throw new InvalidOperationException($"infraStackRef 'silos' output does not contain '{siloName}.{fieldName}'.");
    }
}
