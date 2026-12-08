using GeoAssets.Deploy.Core.Config;
using YamlDotNet.Serialization;

namespace GeoAssets.Deploy.Core.Kubernetes;

public sealed record SiloHelmSpec(
    string Name,
    string TenantDomain,
    string? OrganizationId = null);

public sealed record HelmEnvironmentContext(
    string EnvironmentName,
    bool IsAzure,
    string PodCidr,
    string? AppGatewaySubnetCidr,
    string? WebBackendIpAddress,
    string? GatewayBackendIpAddress,
    IReadOnlyList<SiloHelmSpec> Silos,
    string? LocalRegistry = null,
    bool OtelExportEnabled = false,
    string OtelEndpoint = "http://otel-collector.observability.svc.cluster.local:4317")
{
    public const string DefaultKindCoelbaOrgId = "c1000000-0000-4000-8000-000000000526";

    public static HelmEnvironmentContext ForAzure(
        string environmentName,
        string addressSpace,
        IReadOnlyList<SiloHelmSpec> silos,
        string podCidr = "10.244.0.0/16",
        string? webBackendIpAddress = null,
        string? gatewayBackendIpAddress = null,
        bool otelExportEnabled = false)
    {
        var aksSubnetCidr = ConfigValidators.CidrSubnet(addressSpace, 6, 0);
        var appGwSubnetCidr = ConfigValidators.CidrSubnet(addressSpace, 8, 5);
        var webIp = string.IsNullOrWhiteSpace(webBackendIpAddress)
            ? ConfigValidators.CidrHost(aksSubnetCidr, 1000)
            : webBackendIpAddress;
        var gatewayIp = string.IsNullOrWhiteSpace(gatewayBackendIpAddress)
            ? ConfigValidators.CidrHost(aksSubnetCidr, 1001)
            : gatewayBackendIpAddress;

        return new HelmEnvironmentContext(
            EnvironmentName: environmentName,
            IsAzure: true,
            PodCidr: podCidr,
            AppGatewaySubnetCidr: appGwSubnetCidr,
            WebBackendIpAddress: webIp,
            GatewayBackendIpAddress: gatewayIp,
            Silos: silos,
            OtelExportEnabled: otelExportEnabled);
    }

    public static HelmEnvironmentContext ForStaging(IReadOnlyList<SiloHelmSpec>? silos = null) =>
        ForAzure("staging", "10.41.0.0/16", silos ?? [new SiloHelmSpec("coelba", "coelba.local")]);

    public static HelmEnvironmentContext ForProduction(IReadOnlyList<SiloHelmSpec>? silos = null) =>
        ForAzure("production", "10.40.0.0/16", silos ?? [new SiloHelmSpec("coelba", "coelba.local")]);

    public static HelmEnvironmentContext ForKind(
        string registry = "localhost:5001",
        IReadOnlyList<SiloHelmSpec>? silos = null) =>
        new(
            EnvironmentName: "kind",
            IsAzure: false,
            PodCidr: "10.244.0.0/16",
            AppGatewaySubnetCidr: null,
            WebBackendIpAddress: null,
            GatewayBackendIpAddress: null,
            Silos: silos ?? [new SiloHelmSpec("coelba", "coelba.local", DefaultKindCoelbaOrgId)],
            LocalRegistry: registry,
            OtelExportEnabled: true);
}

/// <summary>
/// Strongly-typed C# builders replacing deploy/helm/environments/{staging,production}/*.yaml and
/// deploy/helm/kind/values/*.yaml with exact parity.
/// </summary>
public static class HelmValuesBuilders
{
    public static Dictionary<string, Dictionary<string, object?>> BuildAll(HelmEnvironmentContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var result = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal)
        {
            ["kernel"] = BuildKernel(ctx)
        };

        foreach (var silo in ctx.Silos)
        {
            result[$"silo-{silo.Name}"] = BuildSilo(ctx, silo);
        }

        result["neutral-operator"] = BuildNeutralOperator(ctx);
        result["field-service"] = BuildFieldService(ctx);
        result["gateway"] = BuildGateway(ctx);
        result["web"] = BuildWeb(ctx);

        return result;
    }

    public static Dictionary<string, object?> BuildKernel(HelmEnvironmentContext ctx)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["secret"] = Dict(("name", "kernel-secrets")),
            ["broker"] = Dict(
                ("transport", "ServiceBus"),
                ("serviceBus", Dict(
                    ("subscriptionName", "kernel-ledger"),
                    ("consumers", Dict(("AssetMutationApply", "kernel-apply")))))),
            ["observability"] = BuildObservability(ctx, "geoassets-server"),
            ["nodeSelector"] = Dict(("geoassets.io/tier", "shared"))
        };

        if (ctx.IsAzure)
        {
            values["secretsStoreCsi"] = Dict(("enabled", true), ("secretProviderClass", "kernel-secrets"));
            values["podLabels"] = Dict(("azure.workload.identity/use", "true"));
        }
        else
        {
            values["replicaCount"] = 1;
            values["image"] = Dict(("repository", $"{ctx.LocalRegistry}/geoassets/server"));
            values["migrations"] = Dict(("image", Dict(
                ("repository", $"{ctx.LocalRegistry}/geoassets/migrations"),
                ("pullPolicy", "Always"))));
            values["networkPolicy"] = Dict(("from", new object[]
            {
                PodPeer("geoassets-gateway", "gateway"),
                PodPeer("geoassets-neutral-operator", "neutral-operator"),
                PodPeer("geoassets-fieldservice", "field-service"),
                OtelCollectorPeer()
            }));
            values["resources"] = Resources("100m", "384Mi", "2", "1Gi");
        }

        return values;
    }

    public static Dictionary<string, object?> BuildSilo(HelmEnvironmentContext ctx, SiloHelmSpec silo)
    {
        ConfigValidators.ValidateSiloName(silo.Name);
        var secretName = $"silo-{silo.Name}-secrets";

        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["forwardedPrefix"] = Dict(("trustedNetworks", new object[] { ctx.PodCidr }))
        };

        if (ctx.IsAzure)
        {
            values["secretsStoreCsi"] = Dict(("enabled", true), ("secretProviderClass", secretName));
            values["podLabels"] = Dict(("azure.workload.identity/use", "true"));
        }
        else
        {
            values["replicaCount"] = 1;
            values["image"] = Dict(("repository", $"{ctx.LocalRegistry}/geoassets/server"));
            values["migrations"] = Dict(("image", Dict(
                ("repository", $"{ctx.LocalRegistry}/geoassets/migrations"),
                ("pullPolicy", "Always"))));

            if (!string.IsNullOrWhiteSpace(silo.OrganizationId))
            {
                values["silo"] = Dict(("organizationId", silo.OrganizationId));
            }

            values["observability"] = BuildObservability(ctx, $"geoassets-server-{silo.Name}");
            values["networkPolicy"] = Dict(
                ("from", new object[]
                {
                    PodPeer("geoassets-gateway", "gateway"),
                    OtelCollectorPeer()
                }),
                ("egress", Dict(
                    ("database", Dict(("to", new object[]
                    {
                        NamespacePodPeer("geoassets-deps", "postgres")
                    }))),
                    ("broker", Dict(
                        ("to", new object[]
                        {
                            NamespacePodPeer("geoassets-deps", "servicebus-emulator")
                        }),
                        ("ports", new object[] { 5672 }))),
                    ("otlp", Dict(("to", new object[]
                    {
                        OtelCollectorPeer()
                    }))))));
            values["resources"] = Resources("100m", "384Mi", "2", "1Gi");
        }

        return values;
    }

    public static Dictionary<string, object?> BuildNeutralOperator(HelmEnvironmentContext ctx)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["kernelBaseUrl"] = "http://kernel:8080",
            ["gatewayBaseUrl"] = "http://gateway:8080",
            ["secret"] = Dict(("name", "neutral-operator-secrets")),
            ["broker"] = Dict(
                ("transport", "ServiceBus"),
                ("serviceBus", Dict(
                    ("consumers", Dict(
                        ("OccupancyApplySagaApplied", "neutral-operator-applied"),
                        ("OccupancyApplySagaRejected", "neutral-operator-rejected")))))),
            ["observability"] = BuildObservability(ctx, "geoassets-neutral-operator-server"),
            ["nodeSelector"] = Dict(("geoassets.io/tier", "shared"))
        };

        if (ctx.IsAzure)
        {
            values["secretsStoreCsi"] = Dict(("enabled", true), ("secretProviderClass", "neutral-operator-secrets"));
            values["podLabels"] = Dict(("azure.workload.identity/use", "true"));
        }
        else
        {
            values["replicaCount"] = 1;
            values["image"] = Dict(("repository", $"{ctx.LocalRegistry}/geoassets/neutral-operator"));
            values["migrations"] = Dict(("image", Dict(
                ("repository", $"{ctx.LocalRegistry}/geoassets/migrations"),
                ("pullPolicy", "Always"))));
            values["siloSources"] = ctx.Silos
                .Where(static s => !string.IsNullOrWhiteSpace(s.OrganizationId))
                .Select(static s => (object)Dict(("tenantDomain", s.TenantDomain), ("organizationId", s.OrganizationId!)))
                .ToArray();
            values["networkPolicy"] = Dict(("from", new object[]
            {
                PodPeer("geoassets-gateway", "gateway"),
                OtelCollectorPeer()
            }));
            values["resources"] = Resources("100m", "256Mi", "1", "768Mi");
        }

        return values;
    }

    public static Dictionary<string, object?> BuildFieldService(HelmEnvironmentContext ctx)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["kernelBaseUrl"] = "http://kernel:8080",
            ["secret"] = Dict(("name", "field-service-secrets")),
            ["observability"] = BuildObservability(ctx, "geoassets-fieldservice-server"),
            ["nodeSelector"] = Dict(("geoassets.io/tier", "shared"))
        };

        if (ctx.IsAzure)
        {
            values["secretsStoreCsi"] = Dict(("enabled", true), ("secretProviderClass", "field-service-secrets"));
            values["podLabels"] = Dict(("azure.workload.identity/use", "true"));
        }
        else
        {
            values["replicaCount"] = 1;
            values["image"] = Dict(("repository", $"{ctx.LocalRegistry}/geoassets/fieldservice"));
            values["migrations"] = Dict(("image", Dict(
                ("repository", $"{ctx.LocalRegistry}/geoassets/migrations"),
                ("pullPolicy", "Always"))));
            values["networkPolicy"] = Dict(("from", new object[]
            {
                PodPeer("geoassets-gateway", "gateway"),
                OtelCollectorPeer()
            }));
            values["resources"] = Resources("100m", "256Mi", "1", "768Mi");
        }

        return values;
    }

    public static Dictionary<string, object?> BuildGateway(HelmEnvironmentContext ctx)
    {
        var siloDestinations = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var silo in ctx.Silos)
        {
            siloDestinations[silo.TenantDomain] = $"http://silo-{silo.Name}:8080";
        }

        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["destinations"] = Dict(
                ("geoAssets", Dict(
                    ("shared", "http://kernel:8080"),
                    ("silos", siloDestinations))),
                ("neutralOperator", Dict(("shared", "http://neutral-operator:8080"))),
                ("fieldService", Dict(("shared", "http://field-service:8080")))),
            ["nodeSelector"] = Dict(("geoassets.io/tier", "shared"))
        };

        if (ctx.IsAzure)
        {
            var appGwCidr = ctx.AppGatewaySubnetCidr
                ?? throw new InvalidOperationException("AppGatewaySubnetCidr is required in Azure mode.");
            var gatewayIp = ctx.GatewayBackendIpAddress
                ?? throw new InvalidOperationException("GatewayBackendIpAddress is required in Azure mode.");

            values["service"] = Dict(
                ("type", "LoadBalancer"),
                ("externalTrafficPolicy", "Local"),
                ("annotations", Dict(
                    ("service.beta.kubernetes.io/azure-load-balancer-internal", "true"),
                    ("service.beta.kubernetes.io/azure-load-balancer-ipv4", gatewayIp))));
            values["rateLimiting"] = Dict(("trustedNetworks", new object[] { appGwCidr }));
            values["networkPolicy"] = Dict(("from", new object[]
            {
                Dict(("ipBlock", Dict(("cidr", appGwCidr)))),
                PodPeer("geoassets-neutral-operator", "neutral-operator")
            }));
        }
        else
        {
            values["replicaCount"] = 1;
            values["image"] = Dict(("repository", $"{ctx.LocalRegistry}/geoassets/gateway"));
            values["cors"] = Dict(("allowedOrigins", new object[] { "http://localhost:8081" }));
            values["observability"] = BuildObservability(ctx, "geoassets-gateway");
            values["rateLimiting"] = Dict(("trustedNetworks", new object[] { ctx.PodCidr }));
            values["ingress"] = Dict(
                ("enabled", true),
                ("className", "traefik"),
                ("host", "api.localhost"));
            values["networkPolicy"] = Dict(("from", new object[]
            {
                NamespacePeer("traefik"),
                PodPeer("geoassets-neutral-operator", "neutral-operator"),
                OtelCollectorPeer()
            }));
            values["resources"] = Resources("50m", "128Mi", "1", "384Mi");
        }

        return values;
    }

    public static Dictionary<string, object?> BuildWeb(HelmEnvironmentContext ctx)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["map"] = Dict(("renderMode", "MapLibre")),
            ["nodeSelector"] = Dict(("geoassets.io/tier", "shared"))
        };

        if (ctx.IsAzure)
        {
            var appGwCidr = ctx.AppGatewaySubnetCidr
                ?? throw new InvalidOperationException("AppGatewaySubnetCidr is required in Azure mode.");
            var webIp = ctx.WebBackendIpAddress
                ?? throw new InvalidOperationException("WebBackendIpAddress is required in Azure mode.");

            values["service"] = Dict(
                ("type", "LoadBalancer"),
                ("externalTrafficPolicy", "Local"),
                ("annotations", Dict(
                    ("service.beta.kubernetes.io/azure-load-balancer-internal", "true"),
                    ("service.beta.kubernetes.io/azure-load-balancer-ipv4", webIp))));
            values["networkPolicy"] = Dict(("from", new object[]
            {
                Dict(("ipBlock", Dict(("cidr", appGwCidr))))
            }));
        }
        else
        {
            values["replicaCount"] = 1;
            values["image"] = Dict(("repository", $"{ctx.LocalRegistry}/geoassets/web"));
            values["gatewayUrl"] = "http://api.localhost:8081";
            values["ingress"] = Dict(
                ("enabled", true),
                ("className", "traefik"),
                ("host", "localhost"));
            values["networkPolicy"] = Dict(("from", new object[]
            {
                NamespacePeer("traefik")
            }));
        }

        return values;
    }

    public static string SerializeToYaml(IReadOnlyDictionary<string, object?> values)
    {
        var serializer = new SerializerBuilder()
            .WithQuotingNecessaryStrings()
            .Build();
        return serializer.Serialize(values);
    }

    private static Dictionary<string, object?> BuildObservability(HelmEnvironmentContext ctx, string serviceName)
    {
        var obs = Dict(("serviceName", serviceName));
        if (ctx.OtelExportEnabled)
        {
            obs["exportEnabled"] = true;
            obs["otlpEndpoint"] = ctx.OtelEndpoint;
        }

        return obs;
    }

    private static Dictionary<string, object?> PodPeer(string appName, string instance) =>
        Dict(("podSelector", Dict(("matchLabels", Dict(
            ("app.kubernetes.io/name", appName),
            ("app.kubernetes.io/instance", instance))))));

    private static Dictionary<string, object?> NamespacePeer(string namespaceName) =>
        Dict(("namespaceSelector", Dict(("matchLabels", Dict(
            ("kubernetes.io/metadata.name", namespaceName))))));

    private static Dictionary<string, object?> NamespacePodPeer(string namespaceName, string appName) =>
        Dict(
            ("namespaceSelector", Dict(("matchLabels", Dict(("kubernetes.io/metadata.name", namespaceName))))),
            ("podSelector", Dict(("matchLabels", Dict(("app.kubernetes.io/name", appName))))));

    private static Dictionary<string, object?> OtelCollectorPeer() =>
        Dict(
            ("namespaceSelector", Dict(("matchLabels", Dict(("kubernetes.io/metadata.name", "observability"))))),
            ("podSelector", Dict(("matchLabels", Dict(
                ("app.kubernetes.io/name", "opentelemetry-collector"),
                ("app.kubernetes.io/instance", "otel-collector"))))));

    private static Dictionary<string, object?> Resources(string reqCpu, string reqMem, string limCpu, string limMem) =>
        Dict(
            ("requests", Dict(("cpu", reqCpu), ("memory", reqMem))),
            ("limits", Dict(("cpu", limCpu), ("memory", limMem))));

    private static Dictionary<string, object?> Dict(params (string Key, object? Value)[] entries)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in entries)
        {
            map[key] = value;
        }

        return map;
    }
}
