using GeoAssets.Deploy.Core.Config;
using Pulumi;
using Aks = Pulumi.AzureNative.ContainerService;
using Resources = Pulumi.AzureNative.Resources;

namespace GeoAssets.Deploy.Core.Azure;

public sealed record SiloComponentArgs(
    SiloPlatformContext Platform,
    SiloSpec Spec);

public sealed class SiloComponent : ComponentResource
{
    public string SiloName { get; }
    public string ReleaseName { get; }
    public string TenantDomain { get; }
    public Output<string> ResourceGroupName { get; }
    public Output<string> KeyVaultName { get; }
    public Output<string> PostgresFqdn { get; }
    public Output<string> IdentityClientId { get; }
    public IReadOnlyList<string> FederatedSubjects { get; }

    public SiloComponent(string name, SiloComponentArgs args, ComponentResourceOptions? options = null)
        : base("geoassets:azure:Silo", name, options)
    {
        ArgumentNullException.ThrowIfNull(args);
        var platform = args.Platform;
        var spec = args.Spec;
        ConfigValidators.ValidateSiloName(spec.Name);

        SiloName = spec.Name;
        ReleaseName = $"silo-{spec.Name}";
        TenantDomain = spec.TenantDomain;

        var tags = new Dictionary<string, string>(platform.Tags, StringComparer.Ordinal)
        {
            ["silo"] = spec.Name
        };

        var rg = new Resources.ResourceGroup($"{name}-rg", new Resources.ResourceGroupArgs
        {
            ResourceGroupName = $"rg-{platform.BaseName}-silo-{spec.Name}",
            Location = platform.Location,
            Tags = NetworkComponent.ToInputMap(tags)
        }, new CustomResourceOptions { Parent = this });

        _ = new Aks.AgentPool($"{name}-pool", new Aks.AgentPoolArgs
        {
            AgentPoolName = $"s{spec.Name}",
            ResourceName = platform.AksClusterName,
            ResourceGroupName = platform.EnvironmentResourceGroupName,
            Mode = Aks.AgentPoolMode.User,
            VmSize = spec.NodePool.VmSize,
            EnableAutoScaling = true,
            MinCount = spec.NodePool.MinCount,
            MaxCount = spec.NodePool.MaxCount,
            Count = spec.NodePool.MinCount,
            AvailabilityZones = AksComponent.ToInputList(platform.Zones),
            VnetSubnetID = platform.AksSubnetId,
            OsSKU = Aks.OSSKU.AzureLinux,
            NodeLabels = { { "geoassets.io/silo", spec.Name } },
            NodeTaints = { $"geoassets.io/silo={spec.Name}:NoSchedule" },
            UpgradeSettings = new Aks.Inputs.AgentPoolUpgradeSettingsArgs
            {
                MaxSurge = "33%"
            },
            Tags = NetworkComponent.ToInputMap(tags)
        }, new CustomResourceOptions
        {
            Parent = this,
            IgnoreChanges = { "count" }
        });

        var keyVault = new KeyVaultComponent($"{name}-kv", new KeyVaultComponentArgs(
            $"kv-{platform.BaseName}-{spec.Name}",
            platform.Location,
            rg.Name,
            platform.SubscriptionId,
            platform.TenantId,
            platform.PrivateEndpointsSubnetId,
            platform.KeyVaultPrivateDnsZoneId,
            platform.DeployerIpRanges,
            platform.KeyVaultOfficerObjectIds,
            AzureBuiltInRoles.KeyVaultSecretsOfficer,
            platform.LogAnalyticsWorkspaceId,
            tags), new ComponentResourceOptions { Parent = this });

        var postgres = new PostgresComponent($"{name}-pg", new PostgresComponentArgs(
            $"psql-{platform.BaseName}-{spec.Name}",
            platform.Location,
            rg.Name,
            platform.PostgresSubnetId,
            platform.PostgresPrivateDnsZoneId,
            spec.Postgres,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [$"geoassets_{spec.Name}"] = "geoassets-connection-string"
            },
            keyVault.VaultName,
            rg.Name,
            tags), new ComponentResourceOptions { Parent = this });

        _ = new ServiceBusConsumerComponent($"{name}-sb", new ServiceBusConsumerComponentArgs(
            ReleaseName,
            platform.EnvironmentResourceGroupName,
            platform.ServiceBusNamespaceName,
            platform.ServiceBusTopicName,
            new Dictionary<string, ServiceBusSubscriptionSpec>(StringComparer.Ordinal)
            {
                [$"{ReleaseName}-ledger"] = new(WorkflowMessageTypes.OrderStateChanged),
                [$"{ReleaseName}-apply"] = new(
                    WorkflowMessageTypes.MutationBatchRequested,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["catalogInstanceId"] = spec.TenantDomain
                    })
            },
            keyVault.VaultName,
            rg.Name,
            "servicebus-connection-string"), new ComponentResourceOptions { Parent = this });

        var identity = new WorkloadIdentityComponent($"{name}-id", new WorkloadIdentityComponentArgs(
            ReleaseName,
            platform.Location,
            rg.Name,
            platform.SubscriptionId,
            platform.OidcIssuerUrl,
            platform.WorkloadNamespace,
            ReleaseName,
            spec.ServiceAccount,
            keyVault.VaultId,
            tags), new ComponentResourceOptions { Parent = this });

        ResourceGroupName = rg.Name;
        KeyVaultName = keyVault.VaultName;
        PostgresFqdn = postgres.Fqdn;
        IdentityClientId = identity.ClientId;
        FederatedSubjects = identity.FederatedSubjects;

        RegisterOutputs(new Dictionary<string, object?>
        {
            ["resourceGroupName"] = ResourceGroupName,
            ["keyVaultName"] = KeyVaultName,
            ["postgresFqdn"] = PostgresFqdn,
            ["identityClientId"] = IdentityClientId,
            ["federatedSubjects"] = FederatedSubjects
        });
    }
}
