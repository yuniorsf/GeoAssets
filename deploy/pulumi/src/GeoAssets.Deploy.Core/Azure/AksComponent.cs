using System.Text.Json;
using GeoAssets.Deploy.Core.Config;
using Pulumi;
using Auth = Pulumi.AzureNative.Authorization;
using Aks = Pulumi.AzureNative.ContainerService;
using ManagedIdentity = Pulumi.AzureNative.ManagedIdentity;
using Monitor = Pulumi.AzureNative.Monitor;
using Network = Pulumi.AzureNative.Network;

namespace GeoAssets.Deploy.Core.Azure;

public sealed record AksComponentArgs(
    string BaseName,
    string Location,
    Input<string> ResourceGroupName,
    string SubscriptionId,
    string KubernetesVersion,
    string SkuTier,
    Input<string> SubnetId,
    IReadOnlyList<string> Zones,
    NodePoolSpec SystemPool,
    NodePoolSpec SharedPool,
    IReadOnlyList<string> ApiServerAuthorizedIpRanges,
    IReadOnlyList<string> AdminGroupObjectIds,
    Input<string> ContainerRegistryId,
    Input<string> LogAnalyticsWorkspaceId,
    string PodCidr,
    string ServiceCidr,
    IReadOnlyDictionary<string, string> Tags);

public sealed class AksComponent : ComponentResource
{
    public Output<string> ClusterId { get; }
    public Output<string> ClusterName { get; }
    public Output<string> OidcIssuerUrl { get; }
    public Output<string> EgressIpAddress { get; }
    public Output<string> KubeletObjectId { get; }

    public AksComponent(string name, AksComponentArgs args, ComponentResourceOptions? options = null)
        : base("geoassets:azure:Aks", name, options)
    {
        ArgumentNullException.ThrowIfNull(args);
        ConfigValidators.ValidateCidrs(args.ApiServerAuthorizedIpRanges, nameof(args.ApiServerAuthorizedIpRanges));
        ConfigValidators.ValidateNonEmptyIds(args.AdminGroupObjectIds, nameof(args.AdminGroupObjectIds));

        var controlPlaneIdentity = new ManagedIdentity.UserAssignedIdentity($"{name}-id", new ManagedIdentity.UserAssignedIdentityArgs
        {
            ResourceName = $"id-aks-{args.BaseName}",
            Location = args.Location,
            ResourceGroupName = args.ResourceGroupName,
            Tags = NetworkComponent.ToInputMap(args.Tags)
        }, new CustomResourceOptions { Parent = this });

        var egressIp = new Network.PublicIPAddress($"{name}-egress-pip", new Network.PublicIPAddressArgs
        {
            PublicIpAddressName = $"pip-aks-{args.BaseName}-egress",
            Location = args.Location,
            ResourceGroupName = args.ResourceGroupName,
            PublicIPAllocationMethod = Network.IPAllocationMethod.Static,
            Sku = new Network.Inputs.PublicIPAddressSkuArgs
            {
                Name = Network.PublicIPAddressSkuName.Standard
            },
            Zones = ToInputList(args.Zones),
            Tags = NetworkComponent.ToInputMap(args.Tags)
        }, new CustomResourceOptions { Parent = this });

        var netContribRole = AzureBuiltInRoles.RoleDefinitionId(args.SubscriptionId, AzureBuiltInRoles.NetworkContributor);

        var subnetRole = new Auth.RoleAssignment($"{name}-role-subnet", new Auth.RoleAssignmentArgs
        {
            Scope = args.SubnetId,
            RoleDefinitionId = netContribRole,
            PrincipalId = controlPlaneIdentity.PrincipalId,
            PrincipalType = Auth.PrincipalType.ServicePrincipal
        }, new CustomResourceOptions { Parent = this });

        var egressIpRole = new Auth.RoleAssignment($"{name}-role-egress", new Auth.RoleAssignmentArgs
        {
            Scope = egressIp.Id,
            RoleDefinitionId = netContribRole,
            PrincipalId = controlPlaneIdentity.PrincipalId,
            PrincipalType = Auth.PrincipalType.ServicePrincipal
        }, new CustomResourceOptions { Parent = this });

        var dnsServiceIp = ConfigValidators.CidrHost(args.ServiceCidr, 10);

        var cluster = new Aks.ManagedCluster($"{name}-aks", new Aks.ManagedClusterArgs
        {
            ResourceName = $"aks-{args.BaseName}",
            Location = args.Location,
            ResourceGroupName = args.ResourceGroupName,
            DnsPrefix = $"aks-{args.BaseName}",
            NodeResourceGroup = $"rg-{args.BaseName}-aks-nodes",
            KubernetesVersion = args.KubernetesVersion,
            Sku = new Aks.Inputs.ManagedClusterSKUArgs
            {
                Name = Aks.ManagedClusterSKUName.Base,
                Tier = string.Equals(args.SkuTier, "Standard", StringComparison.OrdinalIgnoreCase)
                    ? Aks.ManagedClusterSKUTier.Standard
                    : Aks.ManagedClusterSKUTier.Free
            },
            AutoUpgradeProfile = new Aks.Inputs.ManagedClusterAutoUpgradeProfileArgs
            {
                UpgradeChannel = Aks.UpgradeChannel.Patch,
                NodeOSUpgradeChannel = Aks.NodeOSUpgradeChannel.NodeImage
            },
            DisableLocalAccounts = true,
            EnableRBAC = true,
            OidcIssuerProfile = new Aks.Inputs.ManagedClusterOIDCIssuerProfileArgs
            {
                Enabled = true
            },
            SecurityProfile = new Aks.Inputs.ManagedClusterSecurityProfileArgs
            {
                WorkloadIdentity = new Aks.Inputs.ManagedClusterSecurityProfileWorkloadIdentityArgs
                {
                    Enabled = true
                },
                ImageCleaner = new Aks.Inputs.ManagedClusterSecurityProfileImageCleanerArgs
                {
                    Enabled = true,
                    IntervalHours = 48
                }
            },
            AadProfile = new Aks.Inputs.ManagedClusterAADProfileArgs
            {
                Managed = true,
                EnableAzureRBAC = true,
                AdminGroupObjectIDs = ToInputList(args.AdminGroupObjectIds)
            },
            ApiServerAccessProfile = new Aks.Inputs.ManagedClusterAPIServerAccessProfileArgs
            {
                AuthorizedIPRanges = ToInputList(args.ApiServerAuthorizedIpRanges)
            },
            Identity = new Aks.Inputs.ManagedClusterIdentityArgs
            {
                Type = Aks.ResourceIdentityType.UserAssigned,
                UserAssignedIdentities = { controlPlaneIdentity.Id }
            },
            AgentPoolProfiles =
            {
                new Aks.Inputs.ManagedClusterAgentPoolProfileArgs
                {
                    Name = "system",
                    Mode = Aks.AgentPoolMode.System,
                    VmSize = args.SystemPool.VmSize,
                    EnableAutoScaling = true,
                    MinCount = args.SystemPool.MinCount,
                    MaxCount = args.SystemPool.MaxCount,
                    Count = args.SystemPool.MinCount,
                    AvailabilityZones = ToInputList(args.Zones),
                    VnetSubnetID = args.SubnetId,
                    OsSKU = Aks.OSSKU.AzureLinux,
                    NodeTaints = { "CriticalAddonsOnly=true:NoSchedule" },
                    UpgradeSettings = new Aks.Inputs.AgentPoolUpgradeSettingsArgs
                    {
                        MaxSurge = "33%"
                    }
                }
            },
            NetworkProfile = new Aks.Inputs.ContainerServiceNetworkProfileArgs
            {
                NetworkPlugin = Aks.NetworkPlugin.Azure,
                NetworkPluginMode = Aks.NetworkPluginMode.Overlay,
                NetworkDataplane = Aks.NetworkDataplane.Cilium,
                NetworkPolicy = Aks.NetworkPolicy.Cilium,
                LoadBalancerSku = Aks.LoadBalancerSku.Standard,
                OutboundType = Aks.OutboundType.LoadBalancer,
                PodCidr = args.PodCidr,
                ServiceCidr = args.ServiceCidr,
                DnsServiceIP = dnsServiceIp,
                LoadBalancerProfile = new Aks.Inputs.ManagedClusterLoadBalancerProfileArgs
                {
                    OutboundIPs = new Aks.Inputs.ManagedClusterLoadBalancerProfileOutboundIPsArgs
                    {
                        PublicIPs =
                        {
                            new Aks.Inputs.ResourceReferenceArgs { Id = egressIp.Id }
                        }
                    }
                }
            },
            AddonProfiles =
            {
                {
                    "azureKeyvaultSecretsProvider",
                    new Aks.Inputs.ManagedClusterAddonProfileArgs
                    {
                        Enabled = true,
                        Config =
                        {
                            { "enableSecretRotation", "true" },
                            { "rotationPollInterval", "2m" }
                        }
                    }
                },
                {
                    "azurepolicy",
                    new Aks.Inputs.ManagedClusterAddonProfileArgs
                    {
                        Enabled = true
                    }
                },
                {
                    "omsagent",
                    new Aks.Inputs.ManagedClusterAddonProfileArgs
                    {
                        Enabled = true,
                        Config =
                        {
                            { "logAnalyticsWorkspaceResourceID", args.LogAnalyticsWorkspaceId },
                            { "useAADAuth", "true" }
                        }
                    }
                }
            },
            Tags = NetworkComponent.ToInputMap(args.Tags)
        }, new CustomResourceOptions
        {
            Parent = this,
            DependsOn = { subnetRole, egressIpRole },
            IgnoreChanges = { "agentPoolProfiles[0].count" }
        });

        // Maintenance windows: Kubernetes Sunday 00:00-04:00 BRT, Node OS Saturday 00:00-04:00 BRT (Postgres is Tuesday).
        _ = new Aks.MaintenanceConfiguration($"{name}-maint-autoupgrade", new Aks.MaintenanceConfigurationArgs
        {
            ConfigName = "aksManagedAutoUpgradeSchedule",
            ResourceGroupName = args.ResourceGroupName,
            ResourceName = cluster.Name,
            MaintenanceWindow = new Aks.Inputs.MaintenanceWindowArgs
            {
                Schedule = new Aks.Inputs.ScheduleArgs
                {
                    Weekly = new Aks.Inputs.WeeklyScheduleArgs
                    {
                        IntervalWeeks = 1,
                        DayOfWeek = Aks.WeekDay.Sunday
                    }
                },
                DurationHours = 4,
                UtcOffset = "-03:00",
                StartTime = "00:00"
            }
        }, new CustomResourceOptions { Parent = this });

        _ = new Aks.MaintenanceConfiguration($"{name}-maint-nodeos", new Aks.MaintenanceConfigurationArgs
        {
            ConfigName = "aksManagedNodeOSUpgradeSchedule",
            ResourceGroupName = args.ResourceGroupName,
            ResourceName = cluster.Name,
            MaintenanceWindow = new Aks.Inputs.MaintenanceWindowArgs
            {
                Schedule = new Aks.Inputs.ScheduleArgs
                {
                    Weekly = new Aks.Inputs.WeeklyScheduleArgs
                    {
                        IntervalWeeks = 1,
                        DayOfWeek = Aks.WeekDay.Saturday
                    }
                },
                DurationHours = 4,
                UtcOffset = "-03:00",
                StartTime = "00:00"
            }
        }, new CustomResourceOptions { Parent = this });

        _ = new Aks.AgentPool($"{name}-pool-shared", new Aks.AgentPoolArgs
        {
            AgentPoolName = "shared",
            ResourceName = cluster.Name,
            ResourceGroupName = args.ResourceGroupName,
            Mode = Aks.AgentPoolMode.User,
            VmSize = args.SharedPool.VmSize,
            EnableAutoScaling = true,
            MinCount = args.SharedPool.MinCount,
            MaxCount = args.SharedPool.MaxCount,
            Count = args.SharedPool.MinCount,
            AvailabilityZones = ToInputList(args.Zones),
            VnetSubnetID = args.SubnetId,
            OsSKU = Aks.OSSKU.AzureLinux,
            NodeLabels = { { "geoassets.io/tier", "shared" } },
            UpgradeSettings = new Aks.Inputs.AgentPoolUpgradeSettingsArgs
            {
                MaxSurge = "33%"
            },
            Tags = NetworkComponent.ToInputMap(args.Tags)
        }, new CustomResourceOptions
        {
            Parent = this,
            IgnoreChanges = { "count" }
        });

        KubeletObjectId = cluster.IdentityProfile.Apply(profile =>
            profile is not null && profile.TryGetValue("kubeletidentity", out var kubelet)
                ? kubelet.ObjectId ?? string.Empty
                : string.Empty);

        _ = new Auth.RoleAssignment($"{name}-role-acrpull", new Auth.RoleAssignmentArgs
        {
            Scope = args.ContainerRegistryId,
            RoleDefinitionId = AzureBuiltInRoles.RoleDefinitionId(args.SubscriptionId, AzureBuiltInRoles.AcrPull),
            PrincipalId = KubeletObjectId,
            PrincipalType = Auth.PrincipalType.ServicePrincipal
        }, new CustomResourceOptions { Parent = this });

        var dcr = new Monitor.DataCollectionRule($"{name}-dcr", new Monitor.DataCollectionRuleArgs
        {
            DataCollectionRuleName = $"dcr-aks-{args.BaseName}",
            Location = args.Location,
            ResourceGroupName = args.ResourceGroupName,
            Destinations = new Monitor.Inputs.DataCollectionRuleDestinationsArgs
            {
                LogAnalytics =
                {
                    new Monitor.Inputs.LogAnalyticsDestinationArgs
                    {
                        Name = "workspace",
                        WorkspaceResourceId = args.LogAnalyticsWorkspaceId
                    }
                }
            },
            DataFlows =
            {
                new Monitor.Inputs.DataFlowArgs
                {
                    Streams =
                    {
                        "Microsoft-ContainerLogV2",
                        "Microsoft-KubeEvents",
                        "Microsoft-KubePodInventory"
                    },
                    Destinations = { "workspace" }
                }
            },
            DataSources = new Monitor.Inputs.DataCollectionRuleDataSourcesArgs
            {
                Extensions =
                {
                    new Monitor.Inputs.ExtensionDataSourceArgs
                    {
                        Name = "ContainerInsightsExtension",
                        ExtensionName = "ContainerInsights",
                        Streams =
                        {
                            "Microsoft-ContainerLogV2",
                            "Microsoft-KubeEvents",
                            "Microsoft-KubePodInventory"
                        },
                        ExtensionSettings = new Dictionary<string, object>
                        {
                            ["dataCollectionSettings"] = new Dictionary<string, object>
                            {
                                ["interval"] = "1m",
                                ["namespaceFilteringMode"] = "Off",
                                ["enableContainerLogV2"] = true
                            }
                        }
                    }
                }
            },
            Tags = NetworkComponent.ToInputMap(args.Tags)
        }, new CustomResourceOptions { Parent = this });

        _ = new Monitor.DataCollectionRuleAssociation($"{name}-dcra", new Monitor.DataCollectionRuleAssociationArgs
        {
            AssociationName = "ContainerInsightsExtension",
            ResourceUri = cluster.Id,
            DataCollectionRuleId = dcr.Id
        }, new CustomResourceOptions { Parent = this });

        _ = new Monitor.DiagnosticSetting($"{name}-diag-cp", new Monitor.DiagnosticSettingArgs
        {
            Name = "control-plane",
            ResourceUri = cluster.Id,
            WorkspaceId = args.LogAnalyticsWorkspaceId,
            Logs =
            {
                new Monitor.Inputs.LogSettingsArgs { Category = "kube-audit-admin", Enabled = true },
                new Monitor.Inputs.LogSettingsArgs { Category = "guard", Enabled = true }
            }
        }, new CustomResourceOptions { Parent = this });

        // Azure Policy: internal load balancers only (Deny) and Pod Security Standards restricted (Audit).
        _ = new Auth.PolicyAssignment($"{name}-policy-ilb", new Auth.PolicyAssignmentArgs
        {
            PolicyAssignmentName = "aks-internal-load-balancers",
            Scope = cluster.Id,
            PolicyDefinitionId = AzureBuiltInRoles.PolicyInternalLoadBalancers,
            Parameters =
            {
                { "effect", new Auth.Inputs.ParameterValuesValueArgs { Value = "Deny" } }
            }
        }, new CustomResourceOptions { Parent = this });

        _ = new Auth.PolicyAssignment($"{name}-policy-pss", new Auth.PolicyAssignmentArgs
        {
            PolicyAssignmentName = "aks-pod-security-restricted",
            Scope = cluster.Id,
            PolicyDefinitionId = AzureBuiltInRoles.PolicySetPodSecurityRestricted,
            Parameters =
            {
                { "effect", new Auth.Inputs.ParameterValuesValueArgs { Value = "Audit" } }
            }
        }, new CustomResourceOptions { Parent = this });

        ClusterId = cluster.Id;
        ClusterName = cluster.Name;
        OidcIssuerUrl = cluster.OidcIssuerProfile.Apply(p => p?.IssuerURL ?? string.Empty);
        EgressIpAddress = egressIp.IpAddress.Apply(ip => ip ?? string.Empty);

        RegisterOutputs(new Dictionary<string, object?>
        {
            ["clusterId"] = ClusterId,
            ["clusterName"] = ClusterName,
            ["oidcIssuerUrl"] = OidcIssuerUrl,
            ["egressIpAddress"] = EgressIpAddress,
            ["kubeletObjectId"] = KubeletObjectId
        });
    }

    internal static InputList<string> ToInputList(IEnumerable<string> values)
    {
        var list = new InputList<string>();
        foreach (var value in values)
        {
            list.Add(value);
        }

        return list;
    }
}
