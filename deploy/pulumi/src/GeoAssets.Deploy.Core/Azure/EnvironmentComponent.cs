using GeoAssets.Deploy.Core.Config;
using Pulumi;
using Monitor = Pulumi.AzureNative.Monitor;
using Ops = Pulumi.AzureNative.OperationalInsights;
using Resources = Pulumi.AzureNative.Resources;

namespace GeoAssets.Deploy.Core.Azure;

public sealed record EnvironmentComponentArgs(
    EnvironmentSpec Spec,
    string SubscriptionId,
    string TenantId,
    Input<string> ContainerRegistryId);

public sealed record SiloPlatformContext(
    string BaseName,
    string Location,
    string SubscriptionId,
    string TenantId,
    Input<string> EnvironmentResourceGroupName,
    IReadOnlyList<string> Zones,
    Input<string> AksClusterName,
    Input<string> AksSubnetId,
    Input<string> PostgresSubnetId,
    Input<string> PostgresPrivateDnsZoneId,
    Input<string> PrivateEndpointsSubnetId,
    Input<string> KeyVaultPrivateDnsZoneId,
    Input<string> OidcIssuerUrl,
    Input<string> ServiceBusNamespaceName,
    Input<string> ServiceBusTopicName,
    Input<string> LogAnalyticsWorkspaceId,
    IReadOnlyList<string> DeployerIpRanges,
    IReadOnlyList<string> KeyVaultOfficerObjectIds,
    string WorkloadNamespace,
    IReadOnlyDictionary<string, string> Tags);

public sealed class EnvironmentComponent : ComponentResource
{
    private static readonly string[] DefaultZones = ["1", "2", "3"];

    public Output<string> ResourceGroupName { get; }
    public Output<string> AksClusterName { get; }
    public Output<string> AksClusterId { get; }
    public Output<string> AksOidcIssuerUrl { get; }
    public Output<string> AksEgressIpAddress { get; }
    public Output<string> KeyVaultName { get; }
    public Output<string> TlsKeyVaultName { get; }
    public Output<string> PostgresFqdn { get; }
    public Output<string> ServiceBusNamespaceName { get; }
    public Output<string> KernelIdentityClientId { get; }
    public Output<string> NeutralOperatorIdentityClientId { get; }
    public Output<string> FieldServiceIdentityClientId { get; }
    public Output<string?> AppGatewayPublicIpAddress { get; }
    public string WebBackendIpAddress { get; }
    public string GatewayBackendIpAddress { get; }
    public SiloPlatformContext SiloPlatform { get; }

    public EnvironmentComponent(string name, EnvironmentComponentArgs args, ComponentResourceOptions? options = null)
        : base("geoassets:azure:Environment", name, options)
    {
        ArgumentNullException.ThrowIfNull(args);
        var spec = args.Spec;
        var envSuffix = string.Equals(spec.Environment, "production", StringComparison.OrdinalIgnoreCase) ? "prd" : "stg";
        var baseName = $"{spec.NamePrefix}-{envSuffix}";

        var tags = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["environment"] = spec.Environment,
            ["workload"] = "geoassets",
            ["owner"] = spec.Owner,
            ["managed_by"] = "pulumi"
        };

        var rg = new Resources.ResourceGroup($"{name}-rg", new Resources.ResourceGroupArgs
        {
            ResourceGroupName = $"rg-{baseName}",
            Location = spec.Location,
            Tags = NetworkComponent.ToInputMap(tags)
        }, new CustomResourceOptions { Parent = this });

        var logAnalytics = new Ops.Workspace($"{name}-log", new Ops.WorkspaceArgs
        {
            WorkspaceName = $"log-{baseName}",
            Location = spec.Location,
            ResourceGroupName = rg.Name,
            Sku = new Ops.Inputs.WorkspaceSkuArgs
            {
                Name = Ops.WorkspaceSkuNameEnum.PerGB2018
            },
            RetentionInDays = spec.LogRetentionDays,
            WorkspaceCapping = new Ops.Inputs.WorkspaceCappingArgs
            {
                DailyQuotaGb = spec.LogDailyQuotaGb
            },
            Tags = NetworkComponent.ToInputMap(tags)
        }, new CustomResourceOptions { Parent = this });

        var network = new NetworkComponent($"{name}-net", new NetworkComponentArgs(
            baseName,
            spec.Location,
            rg.Name,
            spec.AddressSpace,
            tags), new ComponentResourceOptions { Parent = this });

        var aks = new AksComponent($"{name}-aks", new AksComponentArgs(
            baseName,
            spec.Location,
            rg.Name,
            args.SubscriptionId,
            spec.KubernetesVersion,
            spec.AksSkuTier,
            network.AksSubnetId,
            DefaultZones,
            spec.SystemPool,
            spec.SharedPool,
            spec.ApiServerAuthorizedIpRanges,
            spec.AksAdminGroupObjectIds,
            args.ContainerRegistryId,
            logAnalytics.Id,
            spec.PodCidr,
            spec.ServiceCidr,
            tags), new ComponentResourceOptions { Parent = this });

        var appKeyVault = new KeyVaultComponent($"{name}-kv", new KeyVaultComponentArgs(
            $"kv-{baseName}",
            spec.Location,
            rg.Name,
            args.SubscriptionId,
            args.TenantId,
            network.PrivateEndpointsSubnetId,
            network.KeyVaultPrivateDnsZoneId,
            spec.DeployerIpRanges,
            spec.KeyVaultOfficerObjectIds,
            AzureBuiltInRoles.KeyVaultSecretsOfficer,
            logAnalytics.Id,
            tags), new ComponentResourceOptions { Parent = this });

        var tlsKeyVault = new KeyVaultComponent($"{name}-kv-tls", new KeyVaultComponentArgs(
            $"kv-{baseName}-tls",
            spec.Location,
            rg.Name,
            args.SubscriptionId,
            args.TenantId,
            network.PrivateEndpointsSubnetId,
            network.KeyVaultPrivateDnsZoneId,
            spec.DeployerIpRanges,
            spec.KeyVaultOfficerObjectIds,
            AzureBuiltInRoles.KeyVaultCertificatesOfficer,
            logAnalytics.Id,
            tags), new ComponentResourceOptions { Parent = this });

        var postgres = new PostgresComponent($"{name}-pg", new PostgresComponentArgs(
            $"psql-{baseName}-shared",
            spec.Location,
            rg.Name,
            network.PostgresSubnetId,
            network.PostgresPrivateDnsZoneId,
            spec.SharedPostgres,
            spec.SharedDatabases,
            appKeyVault.VaultName,
            rg.Name,
            tags), new ComponentResourceOptions { Parent = this });

        var shortNameRaw = $"ga{baseName.Replace("-", string.Empty, StringComparison.Ordinal)}";
        var shortName = shortNameRaw.Length > 12 ? shortNameRaw[..12] : shortNameRaw;

        var emailReceivers = new InputList<Monitor.Inputs.EmailReceiverArgs>();
        for (var i = 0; i < spec.AlertEmailAddresses.Count; i++)
        {
            emailReceivers.Add(new Monitor.Inputs.EmailReceiverArgs
            {
                Name = $"email-{i}",
                EmailAddress = spec.AlertEmailAddresses[i],
                UseCommonAlertSchema = true
            });
        }

        var actionGroup = new Monitor.ActionGroup($"{name}-ag", new Monitor.ActionGroupArgs
        {
            ActionGroupName = $"ag-{baseName}",
            ResourceGroupName = rg.Name,
            Location = "global",
            GroupShortName = shortName,
            Enabled = true,
            EmailReceivers = emailReceivers,
            Tags = NetworkComponent.ToInputMap(tags)
        }, new CustomResourceOptions { Parent = this });

        var allowedSbIps = new InputList<string>
        {
            Output.Format($"{aks.EgressIpAddress}/32")
        };
        foreach (var extraIp in spec.ServiceBusExtraIpRanges)
        {
            allowedSbIps.Add(extraIp);
        }

        var serviceBus = new ServiceBusComponent($"{name}-sb", new ServiceBusComponentArgs(
            $"sb-{baseName}",
            spec.Location,
            rg.Name,
            allowedSbIps,
            actionGroup.Id,
            tags), new ComponentResourceOptions { Parent = this });

        _ = new ServiceBusConsumerComponent($"{name}-sb-kernel", new ServiceBusConsumerComponentArgs(
            "kernel",
            rg.Name,
            serviceBus.NamespaceName,
            serviceBus.TopicName,
            new Dictionary<string, ServiceBusSubscriptionSpec>(StringComparer.Ordinal)
            {
                ["kernel-ledger"] = new(WorkflowMessageTypes.OrderStateChanged),
                ["kernel-apply"] = new(
                    WorkflowMessageTypes.MutationBatchRequested,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["catalogInstanceId"] = spec.KernelCatalogInstanceId
                    })
            },
            appKeyVault.VaultName,
            rg.Name,
            "kernel-servicebus-connection-string"), new ComponentResourceOptions { Parent = this });

        _ = new ServiceBusConsumerComponent($"{name}-sb-no", new ServiceBusConsumerComponentArgs(
            "neutral-operator",
            rg.Name,
            serviceBus.NamespaceName,
            serviceBus.TopicName,
            new Dictionary<string, ServiceBusSubscriptionSpec>(StringComparer.Ordinal)
            {
                ["neutral-operator-applied"] = new(WorkflowMessageTypes.MutationBatchApplied),
                ["neutral-operator-rejected"] = new(WorkflowMessageTypes.MutationBatchRejected)
            },
            appKeyVault.VaultName,
            rg.Name,
            "neutral-operator-servicebus-connection-string"), new ComponentResourceOptions { Parent = this });

        var kernelIdentity = new WorkloadIdentityComponent($"{name}-id-kernel", new WorkloadIdentityComponentArgs(
            "kernel",
            spec.Location,
            rg.Name,
            args.SubscriptionId,
            aks.OidcIssuerUrl,
            spec.WorkloadNamespace,
            spec.KernelRelease,
            spec.KernelServiceAccount,
            appKeyVault.VaultId,
            tags), new ComponentResourceOptions { Parent = this });

        var neutralOperatorIdentity = new WorkloadIdentityComponent($"{name}-id-no", new WorkloadIdentityComponentArgs(
            "neutral-operator",
            spec.Location,
            rg.Name,
            args.SubscriptionId,
            aks.OidcIssuerUrl,
            spec.WorkloadNamespace,
            spec.NeutralOperatorRelease,
            spec.NeutralOperatorServiceAccount,
            appKeyVault.VaultId,
            tags), new ComponentResourceOptions { Parent = this });

        var fieldServiceIdentity = new WorkloadIdentityComponent($"{name}-id-fs", new WorkloadIdentityComponentArgs(
            "field-service",
            spec.Location,
            rg.Name,
            args.SubscriptionId,
            aks.OidcIssuerUrl,
            spec.WorkloadNamespace,
            spec.FieldServiceRelease,
            spec.FieldServiceServiceAccount,
            appKeyVault.VaultId,
            tags), new ComponentResourceOptions { Parent = this });

        WebBackendIpAddress = string.IsNullOrWhiteSpace(spec.WebBackendIpAddress)
            ? ConfigValidators.CidrHost(network.AksSubnetCidr, 1000)
            : spec.WebBackendIpAddress;

        GatewayBackendIpAddress = string.IsNullOrWhiteSpace(spec.GatewayBackendIpAddress)
            ? ConfigValidators.CidrHost(network.AksSubnetCidr, 1001)
            : spec.GatewayBackendIpAddress;

        if (spec.TlsCertificatesImported)
        {
            var appGateway = new AppGatewayComponent($"{name}-agw", new AppGatewayComponentArgs(
                baseName,
                spec.Location,
                rg.Name,
                args.SubscriptionId,
                network.AppGatewaySubnetId,
                DefaultZones,
                spec.AppGatewayCapacity.Min,
                spec.AppGatewayCapacity.Max,
                tlsKeyVault.VaultId,
                logAnalytics.Id,
                [
                    new SiteSpec(
                        "app",
                        spec.AppHostName,
                        Output.Format($"{tlsKeyVault.VaultUri}secrets/{spec.AppCertificateName}"),
                        WebBackendIpAddress,
                        8080,
                        "/"),
                    new SiteSpec(
                        "api",
                        spec.ApiHostName,
                        Output.Format($"{tlsKeyVault.VaultUri}secrets/{spec.ApiCertificateName}"),
                        GatewayBackendIpAddress,
                        8080,
                        "/healthz")
                ],
                spec.RequestTimeoutSeconds,
                tags), new ComponentResourceOptions { Parent = this });

            AppGatewayPublicIpAddress = appGateway.PublicIpAddress.Apply(static ip => (string?)ip);
        }
        else
        {
            AppGatewayPublicIpAddress = Output.Create((string?)null);
        }

        ResourceGroupName = rg.Name;
        AksClusterName = aks.ClusterName;
        AksClusterId = aks.ClusterId;
        AksOidcIssuerUrl = aks.OidcIssuerUrl;
        AksEgressIpAddress = aks.EgressIpAddress;
        KeyVaultName = appKeyVault.VaultName;
        TlsKeyVaultName = tlsKeyVault.VaultName;
        PostgresFqdn = postgres.Fqdn;
        ServiceBusNamespaceName = serviceBus.NamespaceName;
        KernelIdentityClientId = kernelIdentity.ClientId;
        NeutralOperatorIdentityClientId = neutralOperatorIdentity.ClientId;
        FieldServiceIdentityClientId = fieldServiceIdentity.ClientId;

        SiloPlatform = new SiloPlatformContext(
            baseName,
            spec.Location,
            args.SubscriptionId,
            args.TenantId,
            rg.Name,
            DefaultZones,
            aks.ClusterName,
            network.AksSubnetId,
            network.PostgresSubnetId,
            network.PostgresPrivateDnsZoneId,
            network.PrivateEndpointsSubnetId,
            network.KeyVaultPrivateDnsZoneId,
            aks.OidcIssuerUrl,
            serviceBus.NamespaceName,
            serviceBus.TopicName,
            logAnalytics.Id,
            spec.DeployerIpRanges,
            spec.KeyVaultOfficerObjectIds,
            spec.WorkloadNamespace,
            tags);

        RegisterOutputs(new Dictionary<string, object?>
        {
            ["resourceGroupName"] = ResourceGroupName,
            ["aksClusterName"] = AksClusterName,
            ["keyVaultName"] = KeyVaultName,
            ["tlsKeyVaultName"] = TlsKeyVaultName,
            ["postgresFqdn"] = PostgresFqdn,
            ["serviceBusNamespaceName"] = ServiceBusNamespaceName,
            ["kernelIdentityClientId"] = KernelIdentityClientId,
            ["neutralOperatorIdentityClientId"] = NeutralOperatorIdentityClientId,
            ["fieldServiceIdentityClientId"] = FieldServiceIdentityClientId,
            ["webBackendIpAddress"] = WebBackendIpAddress,
            ["gatewayBackendIpAddress"] = GatewayBackendIpAddress,
            ["appGatewayPublicIpAddress"] = AppGatewayPublicIpAddress
        });
    }
}
