using GeoAssets.Deploy.Core.Azure;
using GeoAssets.Deploy.Core.Config;
using Pulumi;
using Auth = Pulumi.AzureNative.Authorization;

namespace GeoAssets.Deploy.InfraEnv;

public sealed class InfraEnvStack : Stack
{
    [Output("resourceGroupName")]
    public Output<string> ResourceGroupName { get; }

    [Output("aksClusterName")]
    public Output<string> AksClusterName { get; }

    [Output("aksClusterId")]
    public Output<string> AksClusterId { get; }

    [Output("aksEgressIpAddress")]
    public Output<string> AksEgressIpAddress { get; }

    [Output("tenantId")]
    public Output<string> TenantId { get; }

    [Output("keyVaultName")]
    public Output<string> KeyVaultName { get; }

    [Output("tlsKeyVaultName")]
    public Output<string> TlsKeyVaultName { get; }

    [Output("postgresFqdn")]
    public Output<string> PostgresFqdn { get; }

    [Output("serviceBusNamespaceName")]
    public Output<string> ServiceBusNamespaceName { get; }

    [Output("kernelIdentityClientId")]
    public Output<string> KernelIdentityClientId { get; }

    [Output("neutralOperatorIdentityClientId")]
    public Output<string> NeutralOperatorIdentityClientId { get; }

    [Output("fieldServiceIdentityClientId")]
    public Output<string> FieldServiceIdentityClientId { get; }

    [Output("webBackendIpAddress")]
    public Output<string> WebBackendIpAddress { get; }

    [Output("gatewayBackendIpAddress")]
    public Output<string> GatewayBackendIpAddress { get; }

    [Output("appGatewayPublicIpAddress")]
    public Output<string?> AppGatewayPublicIpAddress { get; }

    [Output("silos")]
    public Output<Dictionary<string, Dictionary<string, object>>> Silos { get; }

    public InfraEnvStack()
    {
        var config = new Config();
        var subscriptionId = config.Get("subscriptionId")
            ?? Environment.GetEnvironmentVariable("ARM_SUBSCRIPTION_ID");
        var tenantId = config.Get("tenantId")
            ?? Environment.GetEnvironmentVariable("ARM_TENANT_ID");

        if (string.IsNullOrWhiteSpace(subscriptionId) || string.IsNullOrWhiteSpace(tenantId))
        {
            var resolvedClientConfig = Auth.GetClientConfig.InvokeAsync().GetAwaiter().GetResult();
            subscriptionId ??= resolvedClientConfig.SubscriptionId;
            tenantId ??= resolvedClientConfig.TenantId;
        }

        Input<string> containerRegistryId;
        var explicitAcrId = config.Get("containerRegistryId");
        if (!string.IsNullOrWhiteSpace(explicitAcrId))
        {
            containerRegistryId = explicitAcrId;
        }
        else
        {
            var sharedStackRefName = config.Require("sharedStackRef");
            var sharedStack = new StackReference(sharedStackRefName);
            containerRegistryId = sharedStack.RequireOutput("registryId").Apply(v => v?.ToString() ?? string.Empty);
        }

        var sharedDatabases = config.GetObject<Dictionary<string, string>>("sharedDatabases")
            ?? new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["geoassets"] = "kernel-connection-string",
                ["geoassets_neutral_operator"] = "neutral-operator-connection-string",
                ["geoassets_fieldservice"] = "field-service-connection-string"
            };

        var envSpec = new EnvironmentSpec(
            Environment: config.Require("environment"),
            NamePrefix: config.Get("namePrefix") ?? "geoassets",
            Location: config.Get("location") ?? "brazilsouth",
            Owner: config.Require("owner"),
            AddressSpace: config.Require("addressSpace"),
            KubernetesVersion: config.Get("kubernetesVersion") ?? "1.32",
            AksSkuTier: config.Get("aksSkuTier") ?? "Free",
            SystemPool: config.RequireObject<NodePoolSpec>("systemPool"),
            SharedPool: config.RequireObject<NodePoolSpec>("sharedPool"),
            ApiServerAuthorizedIpRanges: config.RequireObject<List<string>>("apiServerAuthorizedIpRanges"),
            AksAdminGroupObjectIds: config.RequireObject<List<string>>("aksAdminGroupObjectIds"),
            DeployerIpRanges: config.GetObject<List<string>>("deployerIpRanges") ?? [],
            KeyVaultOfficerObjectIds: config.RequireObject<List<string>>("keyVaultOfficerObjectIds"),
            ServiceBusExtraIpRanges: config.GetObject<List<string>>("serviceBusExtraIpRanges") ?? [],
            AlertEmailAddresses: config.GetObject<List<string>>("alertEmailAddresses") ?? [],
            SharedPostgres: config.RequireObject<PostgresSpec>("sharedPostgres"),
            SharedDatabases: sharedDatabases,
            AppHostName: config.Require("appHostName"),
            ApiHostName: config.Require("apiHostName"),
            TlsCertificatesImported: config.GetBoolean("tlsCertificatesImported") ?? false,
            AppGatewayCapacity: config.RequireObject<AppGatewayCapacitySpec>("appGatewayCapacity"),
            LogRetentionDays: config.GetInt32("logRetentionDays") ?? 30,
            LogDailyQuotaGb: config.GetDouble("logDailyQuotaGb") ?? 1.0,
            PodCidr: config.Get("podCidr") ?? "10.244.0.0/16",
            ServiceCidr: config.Get("serviceCidr") ?? "10.245.0.0/16",
            WorkloadNamespace: config.Get("workloadNamespace") ?? "geoassets",
            KernelCatalogInstanceId: config.Get("kernelCatalogInstanceId") ?? "default",
            KernelRelease: config.Get("kernelRelease") ?? "kernel",
            KernelServiceAccount: config.Get("kernelServiceAccount"),
            NeutralOperatorRelease: config.Get("neutralOperatorRelease") ?? "neutral-operator",
            NeutralOperatorServiceAccount: config.Get("neutralOperatorServiceAccount"),
            WebBackendIpAddress: config.Get("webBackendIpAddress"),
            GatewayBackendIpAddress: config.Get("gatewayBackendIpAddress"));

        var environment = new EnvironmentComponent("environment", new EnvironmentComponentArgs(
            envSpec,
            subscriptionId,
            tenantId,
            containerRegistryId));

        var siloSpecs = config.GetObject<List<SiloSpec>>("silos") ?? [];
        var siloOutputs = new Dictionary<string, Output<Dictionary<string, object>>>(StringComparer.Ordinal);
        foreach (var siloSpec in siloSpecs)
        {
            var silo = new SiloComponent($"silo-{siloSpec.Name}", new SiloComponentArgs(
                environment.SiloPlatform,
                siloSpec));

            siloOutputs[siloSpec.Name] = Output.Tuple(
                silo.ResourceGroupName,
                silo.KeyVaultName,
                silo.PostgresFqdn,
                silo.IdentityClientId).Apply(t => new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["releaseName"] = silo.ReleaseName,
                    ["tenantDomain"] = silo.TenantDomain,
                    ["resourceGroupName"] = t.Item1,
                    ["keyVaultName"] = t.Item2,
                    ["postgresFqdn"] = t.Item3,
                    ["identityClientId"] = t.Item4,
                    ["federatedSubjects"] = silo.FederatedSubjects
                });
        }

        ResourceGroupName = environment.ResourceGroupName;
        AksClusterName = environment.AksClusterName;
        AksClusterId = environment.AksClusterId;
        AksEgressIpAddress = environment.AksEgressIpAddress;
        TenantId = Output.Create(tenantId);
        KeyVaultName = environment.KeyVaultName;
        TlsKeyVaultName = environment.TlsKeyVaultName;
        PostgresFqdn = environment.PostgresFqdn;
        ServiceBusNamespaceName = environment.ServiceBusNamespaceName;
        KernelIdentityClientId = environment.KernelIdentityClientId;
        NeutralOperatorIdentityClientId = environment.NeutralOperatorIdentityClientId;
        FieldServiceIdentityClientId = environment.FieldServiceIdentityClientId;
        WebBackendIpAddress = Output.Create(environment.WebBackendIpAddress);
        GatewayBackendIpAddress = Output.Create(environment.GatewayBackendIpAddress);
        AppGatewayPublicIpAddress = environment.AppGatewayPublicIpAddress;
        Silos = Output.All(siloOutputs.Select(kv => kv.Value.Apply(v => (kv.Key, v))))
            .Apply(entries => entries.ToDictionary(e => e.Key, e => e.v, StringComparer.Ordinal));
    }
}
